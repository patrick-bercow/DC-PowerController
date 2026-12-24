using System.Globalization;
using System.Text;
using Riden.Core.Models;

namespace Riden.Core.Protocol;

/// <summary>
/// Synchronous, thread-safe request/response client for RD-series supplies.
/// Every public operation may block for the configured serial timeout, so UI callers should wrap it in Task.Run.
/// </summary>
public sealed class RidenClient : IDisposable
{
    private readonly ISerialTransport _transport;
    private readonly object _ioLock = new();
    private readonly bool _ownsTransport;
    private byte _address = 1;
    private DeviceInfo? _device;
    private int _lastCurrentRange = 1;
    private int _lastBrightness;

    public event Action<WireLogEntry>? WireLogged;

    public RidenClient(ISerialTransport transport, bool ownsTransport = true)
    {
        _transport = transport;
        _ownsTransport = ownsTransport;
    }

    public bool IsOpen => _transport.IsOpen;
    public DeviceInfo? Device => _device;
    public byte Address => _address;
    public int LastBrightness => _lastBrightness;
    public int LastCurrentRange => _lastCurrentRange;
    public ISerialTransport Transport => _transport;

    public DeviceInfo Connect(string portName, int baudRate, byte address, bool simulated = false)
    {
        lock (_ioLock)
        {
            _transport.Close();
            _transport.Open(portName, baudRate);
            _address = address;
            _lastCurrentRange = 1;
            _device = null;

            try
            {
                // The reference client starts with this text probe. Normal firmware ignores it;
                // bootloader firmware answers with text containing "boot".
                _transport.DiscardBuffers();
                WriteRaw(Encoding.ASCII.GetBytes("queryd\r\n"));
                var probe = new byte[128];
                var probeCount = _transport.Read(probe, 0, probe.Length, 140);
                if (probeCount > 0)
                {
                    var text = Encoding.ASCII.GetString(probe, 0, probeCount);
                    if (text.Contains("boot", StringComparison.OrdinalIgnoreCase))
                        throw new RidenProtocolException("设备处于 Bootloader 模式。请先让设备正常启动，本工具不执行固件刷写。");
                }
                _transport.DiscardBuffers();

                HandshakeData? handshake = null;
                Exception? lastError = null;
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    try
                    {
                        var request = RidenProtocol.BuildReadHoldingRegistersRequest(address, RidenPacket.DeviceInfoStart, RidenPacket.DeviceInfoCount);
                        WriteRaw(request);
                        var frame = ReadFrame(650);
                        handshake = RidenProtocol.ParseHandshake(frame, address);
                        break;
                    }
                    catch (Exception ex) when (ex is RidenTimeoutException or RidenProtocolException)
                    {
                        lastError = ex;
                        Thread.Sleep(60);
                        _transport.DiscardBuffers();
                    }
                }

                if (handshake is null)
                    throw new RidenTimeoutException($"设备未在地址 {address} 应答。请检查端口、波特率、地址和接线。{lastError?.Message}");

                var product = ProductCatalog.FindByProductId(handshake.ProductId)
                    ?? throw new RidenProtocolException($"设备型号 ID {handshake.ProductId} 不在兼容列表中。");

                _lastBrightness = 0;
                try
                {
                    var brightness = ReadHoldingRegistersLocked(RidenPacket.BrightnessRegister, 1, 550);
                    if (brightness.Length == 1) _lastBrightness = brightness[0] & 0xFF;
                }
                catch (Exception ex) when (ex is RidenProtocolException or TimeoutException)
                {
                    // Brightness is optional. Some older firmware revisions do not implement it.
                }

                _device = new DeviceInfo(
                    address,
                    handshake.ProductId,
                    product,
                    handshake.SerialText,
                    handshake.FirmwareRaw,
                    handshake.FirmwareVersion,
                    handshake.FirmwareText,
                    _lastBrightness,
                    simulated);
                return _device;
            }
            catch
            {
                _transport.Close();
                _device = null;
                throw;
            }
        }
    }

    public void Disconnect()
    {
        lock (_ioLock)
        {
            _transport.Close();
            _device = null;
        }
    }

    public DeviceStatus ReadStatus(int timeoutMs = 850)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            var regs = ReadHoldingRegistersLocked(RidenPacket.StatusStart, RidenPacket.StatusCount, timeoutMs);
            if (regs.Length != RidenPacket.StatusCount)
                throw new RidenProtocolException("状态响应长度不正确。");
            if (device.Product.HasSelectableCurrentRange)
                _lastCurrentRange = regs[16] == 0 ? 0 : 1;
            return DeviceStatus.FromRegisters(device, regs, DateTimeOffset.Now);
        }
    }

    public ushort[] ReadHoldingRegisters(ushort start, ushort count, int timeoutMs = 850)
    {
        lock (_ioLock)
        {
            RequireDevice();
            return ReadHoldingRegistersLocked(start, count, timeoutMs);
        }
    }

    public void SetVoltage(double volts)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            var raw = EncodeScaled(volts, device.Product.VoltageDecimals);
            WriteSingleRegisterLocked(RidenPacket.SetVoltageRegister, raw, 850);
        }
    }

    public void SetCurrent(double amperes)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            var range = device.Product.HasSelectableCurrentRange ? _lastCurrentRange : 1;
            var raw = EncodeScaled(amperes, device.Product.CurrentDecimalsFor(range));
            WriteSingleRegisterLocked(RidenPacket.SetCurrentRegister, raw, 850);
        }
    }

    public void SetVoltageCurrent(double volts, double amperes)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            var range = device.Product.HasSelectableCurrentRange ? _lastCurrentRange : 1;
            var values = new[]
            {
                EncodeScaled(volts, device.Product.VoltageDecimals),
                EncodeScaled(amperes, device.Product.CurrentDecimalsFor(range)),
            };
            WriteMultipleRegistersLocked(RidenPacket.SetVoltageRegister, values, 1000);
        }
    }

    public void SetOutputEnabled(bool enabled)
    {
        lock (_ioLock)
        {
            RequireDevice();
            WriteSingleRegisterLocked(RidenPacket.OutputRegister, (ushort)(enabled ? 1 : 0), 850);
        }
    }

    public void SetCurrentRange(int range)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            if (!device.Product.HasSelectableCurrentRange)
                throw new NotSupportedException("该型号不支持 6 A / 12 A 量程切换。");
            range = range == 0 ? 0 : 1;
            WriteSingleRegisterLocked(RidenPacket.CurrentRangeRegister, (ushort)range, 850);
            _lastCurrentRange = range;
        }
    }

    public void SetBrightness(int level)
    {
        lock (_ioLock)
        {
            RequireDevice();
            var value = (ushort)Math.Clamp(level, 0, 5);
            WriteSingleRegisterLocked(RidenPacket.BrightnessRegister, value, 850);
            _lastBrightness = value;
        }
    }

    public void SynchronizeClock(DateTime localTime)
    {
        lock (_ioLock)
        {
            RequireDevice();
            ushort[] values =
            [
                (ushort)localTime.Year,
                (ushort)localTime.Month,
                (ushort)localTime.Day,
                (ushort)localTime.Hour,
                (ushort)localTime.Minute,
                (ushort)localTime.Second,
            ];
            WriteMultipleRegistersLocked(RidenPacket.ClockStartRegister, values, 1000);
        }
    }

    public Preset ReadPreset(int index)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            index = ValidatePresetIndex(index);
            var count = (ushort)PresetRegisterCount(device);
            var start = PresetStart(device, index);
            var regs = ReadHoldingRegistersLocked(start, count, 850);
            var range = device.Product.HasSelectableCurrentRange ? (regs[4] == 0 ? 0 : 1) : 1;
            return new Preset(
                index,
                regs[0] / Math.Pow(10, device.Product.VoltageDecimals),
                regs[1] / Math.Pow(10, device.Product.CurrentDecimalsFor(range)),
                regs[2] / Math.Pow(10, device.Product.VoltageDecimals),
                regs[3] / Math.Pow(10, device.Product.CurrentDecimalsFor(range)),
                range);
        }
    }

    public void WritePreset(Preset preset)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            var index = ValidatePresetIndex(preset.Index);
            var range = device.Product.HasSelectableCurrentRange ? (preset.CurrentRange == 0 ? 0 : 1) : 1;
            var cdec = device.Product.CurrentDecimalsFor(range);
            var values = new List<ushort>
            {
                EncodeScaled(preset.Voltage, device.Product.VoltageDecimals),
                EncodeScaled(preset.Current, cdec),
                EncodeScaled(preset.OverVoltageProtection, device.Product.VoltageDecimals),
                EncodeScaled(preset.OverCurrentProtection, cdec),
            };
            if (device.Product.HasSelectableCurrentRange) values.Add((ushort)range);
            WriteMultipleRegistersLocked(PresetStart(device, index), values, 1200);
        }
    }

    public void ApplyPreset(Preset preset)
    {
        lock (_ioLock)
        {
            var device = RequireDevice();
            var range = device.Product.HasSelectableCurrentRange ? (preset.CurrentRange == 0 ? 0 : 1) : 1;
            if (device.Product.HasSelectableCurrentRange)
            {
                WriteSingleRegisterLocked(RidenPacket.CurrentRangeRegister, (ushort)range, 850);
                _lastCurrentRange = range;
            }
            var values = new[]
            {
                EncodeScaled(preset.Voltage, device.Product.VoltageDecimals),
                EncodeScaled(preset.Current, device.Product.CurrentDecimalsFor(range)),
            };
            WriteMultipleRegistersLocked(RidenPacket.SetVoltageRegister, values, 1000);
        }
    }

    private ushort[] ReadHoldingRegistersLocked(ushort start, ushort count, int timeoutMs)
    {
        var request = RidenProtocol.BuildReadHoldingRegistersRequest(_address, start, count);
        _transport.DiscardBuffers();
        WriteRaw(request);
        var frame = ReadFrame(timeoutMs);
        return RidenProtocol.ParseRegisterResponse(frame, _address, count);
    }

    private void WriteSingleRegisterLocked(ushort register, ushort value, int timeoutMs)
    {
        var request = RidenProtocol.BuildWriteSingleRegisterRequest(_address, register, value);
        _transport.DiscardBuffers();
        WriteRaw(request);
        var frame = ReadFrame(timeoutMs);
        RidenProtocol.ValidateWriteResponse(frame, _address, RidenPacket.WriteSingleRegister, register, value);
    }

    private void WriteMultipleRegistersLocked(ushort start, IReadOnlyList<ushort> values, int timeoutMs)
    {
        var request = RidenProtocol.BuildWriteMultipleRegistersRequest(_address, start, values);
        _transport.DiscardBuffers();
        WriteRaw(request);
        var frame = ReadFrame(timeoutMs);
        RidenProtocol.ValidateWriteResponse(frame, _address, RidenPacket.WriteMultipleRegisters, start, (ushort)values.Count);
    }

    private void WriteRaw(byte[] data)
    {
        _transport.Write(data, 0, data.Length);
        WireLogged?.Invoke(new WireLogEntry(DateTimeOffset.Now, true, data.ToArray()));
    }

    private byte[] ReadFrame(int timeoutMs)
    {
        var pending = new List<byte>(128);
        var scratch = new byte[128];
        var started = Environment.TickCount64;
        var deadline = started + Math.Max(50, timeoutMs);
        while (true)
        {
            var remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0) break;

            var read = _transport.Read(scratch, 0, scratch.Length, Math.Min(remaining, 100));
            if (read > 0)
            {
                for (var i = 0; i < read; i++) pending.Add(scratch[i]);
                if (RidenProtocol.TryExtractFrame(pending, out var frame, out var consumed))
                {
                    pending.RemoveRange(0, consumed);
                    WireLogged?.Invoke(new WireLogEntry(DateTimeOffset.Now, false, frame));
                    return frame;
                }
                if (pending.Count > 1024)
                    pending.RemoveRange(0, pending.Count - 512);
            }
            else
            {
                // Some transports return immediately with zero bytes; avoid a hot spin.
                Thread.Sleep(2);
            }
        }

        throw new RidenTimeoutException($"等待设备响应超时（{timeoutMs} ms）。");
    }

    private DeviceInfo RequireDevice()
        => _device ?? throw new InvalidOperationException("设备尚未连接。");

    private static ushort EncodeScaled(double value, int decimals)
    {
        var scaled = Math.Round(value * Math.Pow(10, decimals), MidpointRounding.AwayFromZero);
        return (ushort)Math.Clamp(scaled, 0, ushort.MaxValue);
    }

    private static int ValidatePresetIndex(int index)
    {
        if (index is < 0 or >= RidenPacket.PresetCount)
            throw new ArgumentOutOfRangeException(nameof(index));
        return index;
    }

    private static int PresetRegisterCount(DeviceInfo device)
        => device.Product.HasSelectableCurrentRange ? 5 : 4;

    private static ushort PresetStart(DeviceInfo device, int index)
        => checked((ushort)(RidenPacket.PresetMemoryStart + index * PresetRegisterCount(device)));

    public void Dispose()
    {
        if (_ownsTransport) _transport.Dispose();
        else _transport.Close();
    }
}
