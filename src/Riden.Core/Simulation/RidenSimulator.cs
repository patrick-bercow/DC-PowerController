using System.Globalization;
using Riden.Core.Models;
using Riden.Core.Protocol;

namespace Riden.Core.Simulation;

/// <summary>
/// A deterministic-ish RD6012P Modbus slave used for demos and tests. It implements enough of
/// the observed device behavior to exercise handshake, polling, settings, presets, clock and brightness.
/// </summary>
public sealed class RidenSimulator
{
    private readonly object _gate = new();
    private readonly ushort[] _holding = new ushort[256];
    private DateTimeOffset _lastUpdate = DateTimeOffset.UtcNow;
    private TimeSpan _timeOffset;
    private double _outputVoltage;
    private double _outputCurrent;
    private long _batteryAhMilli;
    private long _batteryWhMilli;
    private bool _wasOutputOn;

    public ProductSpec Product => ProductCatalog.FindByModelId("60125")!;
    public byte SlaveAddress { get; set; } = 1;
    public uint SerialNumber { get; set; } = 60120001;
    public int FirmwareRaw { get; set; } = 119;
    public double LoadResistanceOhm { get; set; } = 10.0;
    public double InputVoltageVolts { get; set; } = 48.0;

    public RidenSimulator()
    {
        ResetToDefaults();
    }

    public ushort[] SnapshotHoldingRegisters()
    {
        lock (_gate)
        {
            UpdateDynamicsLocked();
            return _holding.ToArray();
        }
    }

    public void SetOutputEnabledForDemo(bool enabled)
    {
        lock (_gate)
        {
            _holding[RidenPacket.OutputRegister] = (ushort)(enabled ? 1 : 0);
            UpdateDynamicsLocked();
        }
    }

    /// <summary>Advance the simulator clock used for output ramping and energy counters.</summary>
    public void Advance(TimeSpan delta)
    {
        lock (_gate)
        {
            _timeOffset += delta;
            UpdateDynamicsLocked();
        }
    }

    public void ResetToDefaults()
    {
        lock (_gate)
        {
            Array.Clear(_holding);
            _holding[0] = 60125;
            _holding[1] = (ushort)(SerialNumber >> 16);
            _holding[2] = (ushort)(SerialNumber & 0xFFFF);
            _holding[3] = (ushort)FirmwareRaw;

            _holding[4] = 0;                 // temperature sign: positive
            _holding[5] = 29;                // deg C
            _holding[6] = 0;                 // deg F sign
            _holding[7] = 84;                // deg F
            _holding[8] = 5000;              // 5.000 V set
            _holding[9] = 1000;              // 1.000 A set at 12 A range
            _holding[14] = 4800;             // 48.00 V input (enough headroom for the 24 V demo program)
            _holding[18] = 0;                // output off
            _holding[20] = 1;                // 0-12 A range
            _holding[32] = 0;                // battery charge terminal not connected on a plain electronic load
            _holding[33] = 1260;             // 12.60 V battery
            _holding[35] = 28;               // battery deg C
            _holding[37] = 82;               // battery deg F
            _holding[72] = 2;                // backlight level

            var now = DateTime.Now;
            _holding[48] = (ushort)now.Year;
            _holding[49] = (ushort)now.Month;
            _holding[50] = (ushort)now.Day;
            _holding[51] = (ushort)now.Hour;
            _holding[52] = (ushort)now.Minute;
            _holding[53] = (ushort)now.Second;

            var defaults = new (double V, double I, double Ovp, double Ocp, int Range)[]
            {
                (5.0, 1.0, 6.0, 1.2, 1),
                (9.0, 2.0, 10.0, 2.5, 1),
                (12.0, 3.0, 13.0, 3.5, 1),
                (15.0, 4.0, 16.0, 4.5, 1),
                (24.0, 5.0, 25.0, 5.5, 1),
                (36.0, 6.0, 37.0, 6.5, 1),
                (48.0, 8.0, 49.0, 8.5, 1),
                (5.0, 0.5000, 5.5, 0.6000, 0),
                (30.0, 10.0, 31.0, 11.0, 1),
            };
            for (var i = 0; i < defaults.Length; i++)
            {
                var d = defaults[i];
                var start = PresetStart(i);
                _holding[start] = Encode(d.V, 3);
                _holding[start + 1] = Encode(d.I, Product.CurrentDecimalsFor(d.Range));
                _holding[start + 2] = Encode(d.Ovp, 3);
                _holding[start + 3] = Encode(d.Ocp, Product.CurrentDecimalsFor(d.Range));
                _holding[start + 4] = (ushort)d.Range;
            }

            _outputVoltage = 0;
            _outputCurrent = 0;
            _batteryAhMilli = 0;
            _batteryWhMilli = 0;
            _wasOutputOn = false;
            _timeOffset = TimeSpan.Zero;
            _lastUpdate = DateTimeOffset.UtcNow;
            UpdateDynamicsLocked();
        }
    }

    public byte[]? HandleRequest(byte[] request)
    {
        if (request.Length < 8 || !Crc16.IsValid(request)) return null;

        lock (_gate)
        {
            if (request[0] != SlaveAddress) return null;
            UpdateDynamicsLocked();
            var fc = request[1];

            try
            {
                return fc switch
                {
                    RidenPacket.ReadHoldingRegisters => HandleRead(request),
                    RidenPacket.WriteSingleRegister => HandleWriteSingle(request),
                    RidenPacket.WriteMultipleRegisters => HandleWriteMultiple(request),
                    _ => RidenProtocol.BuildExceptionResponse(SlaveAddress, fc, 0x01),
                };
            }
            catch (Exception)
            {
                return RidenProtocol.BuildExceptionResponse(SlaveAddress, fc, 0x04);
            }
        }
    }

    private byte[] HandleRead(byte[] request)
    {
        var start = (ushort)((request[2] << 8) | request[3]);
        var count = (ushort)((request[4] << 8) | request[5]);
        if (count is 0 or > 125 || start + count > _holding.Length)
            return RidenProtocol.BuildExceptionResponse(SlaveAddress, request[1], 0x02);

        var values = new ushort[count];
        Array.Copy(_holding, start, values, 0, count);
        return RidenProtocol.BuildReadResponse(SlaveAddress, values);
    }

    private byte[] HandleWriteSingle(byte[] request)
    {
        var register = (ushort)((request[2] << 8) | request[3]);
        var value = (ushort)((request[4] << 8) | request[5]);
        if (register >= _holding.Length)
            return RidenProtocol.BuildExceptionResponse(SlaveAddress, request[1], 0x02);

        if (register == RidenPacket.OutputRegister) value = (ushort)(value == 0 ? 0 : 1);
        else if (register == RidenPacket.CurrentRangeRegister)
        {
            var oldRange = _holding[register] == 0 ? 0 : 1;
            var newRange = value == 0 ? 0 : 1;
            if (oldRange != newRange)
            {
                var amps = _holding[RidenPacket.SetCurrentRegister] / Math.Pow(10, Product.CurrentDecimalsFor(oldRange));
                var newDecimals = Product.CurrentDecimalsFor(newRange);
                var newMaximum = Product.MaxCurrentFor(newRange);
                _holding[RidenPacket.SetCurrentRegister] = Encode(Math.Min(amps, newMaximum), newDecimals);
            }
            value = (ushort)newRange;
        }
        else if (register == RidenPacket.BrightnessRegister) value = (ushort)Math.Clamp((int)value, 0, 5);
        else if (register == RidenPacket.SetVoltageRegister) value = (ushort)Math.Min(value, Encode(Product.MaxVoltage, Product.VoltageDecimals));
        else if (register == RidenPacket.SetCurrentRegister)
        {
            var range = _holding[RidenPacket.CurrentRangeRegister] == 0 ? 0 : 1;
            value = (ushort)Math.Min(value, Encode(Product.MaxCurrentFor(range), Product.CurrentDecimalsFor(range)));
        }
        else if (register == RidenPacket.SelectedPresetRegister && value < RidenPacket.PresetCount)
        {
            LoadPresetIntoActive(value);
        }

        _holding[register] = value;
        UpdateDynamicsLocked();
        return RidenProtocol.BuildWriteSingleResponse(SlaveAddress, register, value);
    }

    private byte[] HandleWriteMultiple(byte[] request)
    {
        if (request.Length < 9) return RidenProtocol.BuildExceptionResponse(SlaveAddress, request[1], 0x03);
        var start = (ushort)((request[2] << 8) | request[3]);
        var count = (ushort)((request[4] << 8) | request[5]);
        var byteCount = request[6];
        if (byteCount != count * 2 || request.Length != 9 + byteCount)
            return RidenProtocol.BuildExceptionResponse(SlaveAddress, request[1], 0x03);
        if (start + count > _holding.Length)
            return RidenProtocol.BuildExceptionResponse(SlaveAddress, request[1], 0x02);

        var values = new ushort[count];
        for (var i = 0; i < count; i++)
            values[i] = (ushort)((request[7 + i * 2] << 8) | request[8 + i * 2]);

        if (start == RidenPacket.SetVoltageRegister && count >= 2)
        {
            values[0] = (ushort)Math.Min(values[0], Encode(Product.MaxVoltage, Product.VoltageDecimals));
            var range = _holding[RidenPacket.CurrentRangeRegister] == 0 ? 0 : 1;
            values[1] = (ushort)Math.Min(values[1], Encode(Product.MaxCurrentFor(range), Product.CurrentDecimalsFor(range)));
        }
        if (start == RidenPacket.ClockStartRegister && count == RidenPacket.ClockRegisterCount)
        {
            values[0] = (ushort)Math.Clamp((int)values[0], 2000, 2200);
            values[1] = (ushort)Math.Clamp((int)values[1], 1, 12);
            values[2] = (ushort)Math.Clamp((int)values[2], 1, 31);
            values[3] = (ushort)Math.Clamp((int)values[3], 0, 23);
            values[4] = (ushort)Math.Clamp((int)values[4], 0, 59);
            values[5] = (ushort)Math.Clamp((int)values[5], 0, 59);
        }
        if (start >= RidenPacket.PresetMemoryStart)
        {
            // Keep presets inside safe, displayable ranges.
            for (var i = 0; i < count; i++)
            {
                if ((start + i - RidenPacket.PresetMemoryStart) % 5 == 4) values[i] = (ushort)(values[i] == 0 ? 0 : 1);
            }
        }

        Array.Copy(values, 0, _holding, start, count);
        UpdateDynamicsLocked();
        return RidenProtocol.BuildWriteMultipleResponse(SlaveAddress, start, count);
    }

    private void LoadPresetIntoActive(ushort index)
    {
        var start = PresetStart(index);
        _holding[RidenPacket.CurrentRangeRegister] = _holding[start + 4];
        _holding[RidenPacket.SetVoltageRegister] = _holding[start];
        _holding[RidenPacket.SetCurrentRegister] = _holding[start + 1];
    }

    private void UpdateDynamicsLocked()
    {
        var now = DateTimeOffset.UtcNow + _timeOffset;
        var elapsed = (now - _lastUpdate).TotalSeconds;
        if (elapsed < 0) elapsed = 0;
        if (elapsed > 2) elapsed = 2;
        _lastUpdate = now;

        var enabled = _holding[RidenPacket.OutputRegister] != 0;
        if (enabled && !_wasOutputOn)
        {
            // A fresh output session starts with an empty energy counter.
            _batteryAhMilli = 0;
            _batteryWhMilli = 0;
        }
        _wasOutputOn = enabled;

        var range = _holding[RidenPacket.CurrentRangeRegister] == 0 ? 0 : 1;
        var vdec = Product.VoltageDecimals;
        var cdec = Product.CurrentDecimalsFor(range);
        var setVoltage = _holding[RidenPacket.SetVoltageRegister] / Math.Pow(10, vdec);
        var setCurrent = _holding[RidenPacket.SetCurrentRegister] / Math.Pow(10, cdec);
        var resistance = Math.Max(0.1, LoadResistanceOhm);

        double targetVoltage;
        double targetCurrent;
        var constantCurrent = false;
        if (!enabled || setVoltage <= 0 || setCurrent <= 0)
        {
            targetVoltage = 0;
            targetCurrent = 0;
        }
        else if (setVoltage / resistance > setCurrent)
        {
            constantCurrent = true;
            targetCurrent = setCurrent;
            targetVoltage = Math.Min(setVoltage, setCurrent * resistance);
        }
        else
        {
            targetVoltage = setVoltage;
            targetCurrent = setVoltage / resistance;
        }

        var alpha = elapsed <= 0 ? 0 : 1 - Math.Exp(-elapsed / 0.08);
        _outputVoltage += (targetVoltage - _outputVoltage) * alpha;
        _outputCurrent += (targetCurrent - _outputCurrent) * alpha;
        if (!enabled && _outputVoltage < 0.001) _outputVoltage = 0;
        if (!enabled && _outputCurrent < 0.0001) _outputCurrent = 0;

        var outPower = _outputVoltage * _outputCurrent;
        var powerRaw = (uint)Math.Round(outPower * Math.Pow(10, Product.PowerDecimals));
        var voutRaw = (ushort)Math.Clamp((int)Math.Round(_outputVoltage * Math.Pow(10, vdec)), 0, 61000);
        var ioutRaw = (ushort)Math.Clamp((int)Math.Round(_outputCurrent * Math.Pow(10, cdec)), 0, 61000);
        _holding[10] = voutRaw;
        _holding[11] = ioutRaw;
        _holding[12] = (ushort)(powerRaw >> 16);
        _holding[13] = (ushort)(powerRaw & 0xFFFF);
        _holding[14] = Encode(InputVoltageVolts, 2);
        _holding[17] = (ushort)(constantCurrent && _outputCurrent > 0.15 * Math.Max(setCurrent, 0.0001) ? 1 : 0);

        var tempC = (int)Math.Round(27 + outPower * 0.55);
        _holding[4] = 0;
        _holding[5] = (ushort)Math.Clamp(tempC, 0, 999);
        _holding[6] = 0;
        _holding[7] = (ushort)Math.Clamp((int)Math.Round(tempC * 9.0 / 5.0 + 32), 0, 999);

        if (enabled && elapsed > 0)
        {
            // Accumulators are stored in milli-ampere-hours / milli-watt-hours.
            _batteryAhMilli += (long)Math.Round(_outputCurrent * elapsed * 1000 / 3600.0);
            _batteryWhMilli += (long)Math.Round(outPower * elapsed * 1000 / 3600.0);
        }
        _holding[32] = 0;                      // no battery is attached to the simulated charger terminal
        _holding[33] = Encode(12.6, 2);
        _holding[34] = 0;
        _holding[35] = 28;
        _holding[36] = 0;
        _holding[37] = 82;
        _holding[38] = (ushort)((ulong)_batteryAhMilli >> 16);
        _holding[39] = (ushort)(_batteryAhMilli & 0xFFFF);
        _holding[40] = (ushort)((ulong)_batteryWhMilli >> 16);
        _holding[41] = (ushort)(_batteryWhMilli & 0xFFFF);
        _holding[15] = 0;
        _holding[16] = 0;
    }

    private static ushort Encode(double value, int decimals)
    {
        var scaled = Math.Round(value * Math.Pow(10, decimals), MidpointRounding.AwayFromZero);
        return (ushort)Math.Clamp(scaled, 0, ushort.MaxValue);
    }

    private static ushort PresetStart(int index) => (ushort)(RidenPacket.PresetMemoryStart + index * 5);
}
