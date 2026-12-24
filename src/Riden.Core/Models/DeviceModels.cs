using System.Globalization;

namespace Riden.Core.Models;

public sealed record DeviceInfo(
    int SlaveAddress,
    int ProductId,
    ProductSpec Product,
    string SerialNumber,
    int FirmwareRaw,
    double FirmwareVersion,
    string FirmwareText,
    int Brightness,
    bool IsSimulated = false);

public enum RegulationMode
{
    ConstantVoltage = 0,
    ConstantCurrent = 1,
    Unknown = 255,
}

public enum ProtectionState
{
    Normal = 0,
    OverVoltage = 1,
    OverCurrent = 2,
    OverTemperature = 3,
}

/// <summary>
/// Decoded view of the 38 holding registers returned from address 4 by a status poll.
/// </summary>
public sealed class DeviceStatus
{
    public required DeviceInfo Device { get; init; }
    public required ushort[] Registers { get; init; }
    public required DateTimeOffset Timestamp { get; init; }

    public double SetVoltage { get; init; }
    public double SetCurrent { get; init; }
    public double OutputVoltage { get; init; }
    public double OutputCurrent { get; init; }
    public double OutputPower { get; init; }
    public double InputVoltage { get; init; }
    public double SystemTemperatureC { get; init; }
    public double SystemTemperatureF { get; init; }
    public bool KeyLocked { get; init; }
    public ProtectionState Protection { get; init; }
    public RegulationMode Regulation { get; init; }
    public bool OutputEnabled { get; init; }
    public int CurrentRange { get; init; }
    public int RawCurrentRange { get; init; }

    public bool BatteryConnected { get; init; }
    public double BatteryVoltage { get; init; }
    public int? BatteryTemperatureC { get; init; }
    public int BatteryTemperatureF { get; init; }
    public double BatteryAh { get; init; }
    public double BatteryWh { get; init; }

    public int CurrentDecimals => Device.Product.CurrentDecimalsFor(CurrentRange);
    public string OutputVoltageText => Device.Product.FormatVoltage(OutputVoltage);
    public string OutputCurrentText => Device.Product.FormatCurrent(OutputCurrent, CurrentRange);
    public string OutputPowerText => Device.Product.FormatPower(OutputPower);
    public string SetVoltageText => Device.Product.FormatVoltage(SetVoltage);
    public string SetCurrentText => Device.Product.FormatCurrent(SetCurrent, CurrentRange);
    public string InputVoltageText => InputVoltage.ToString("00.00", CultureInfo.InvariantCulture);

    public static DeviceStatus FromRegisters(DeviceInfo device, ushort[] regs, DateTimeOffset? timestamp = null)
    {
        if (regs.Length < 38)
            throw new ArgumentException("A status response must contain at least 38 registers.", nameof(regs));

        var product = device.Product;
        var rawRange = product.HasSelectableCurrentRange ? (regs[16] == 0 ? 0 : 1) : 1;
        var vdec = product.VoltageDecimals;
        var cdec = product.CurrentDecimalsFor(rawRange);
        var pdec = product.PowerDecimals;

        var powerRaw = ((uint)regs[8] << 16) | regs[9];
        var ahRaw = ((uint)regs[34] << 16) | regs[35];
        var whRaw = ((uint)regs[36] << 16) | regs[37];

        var modeRaw = regs[13];
        var protection = regs[12] switch
        {
            0 => ProtectionState.Normal,
            1 => ProtectionState.OverVoltage,
            2 => ProtectionState.OverCurrent,
            _ => ProtectionState.OverTemperature,
        };

        var tempSign = SignFromRegister(regs[0]);
        var tempFSign = SignFromRegister(regs[2]);
        var batterySign = SignFromRegister(regs[30]);
        var batteryFSign = SignFromRegister(regs[32]);
        int? batteryC = batterySign == -1 && regs[31] > 40 ? null : batterySign * (int)regs[31];

        return new DeviceStatus
        {
            Device = device,
            Registers = regs,
            Timestamp = timestamp ?? DateTimeOffset.Now,
            SetVoltage = regs[4] / Math.Pow(10, vdec),
            SetCurrent = regs[5] / Math.Pow(10, cdec),
            OutputVoltage = regs[6] / Math.Pow(10, vdec),
            OutputCurrent = regs[7] / Math.Pow(10, cdec),
            OutputPower = powerRaw / Math.Pow(10, pdec),
            InputVoltage = regs[10] / 100.0,
            SystemTemperatureC = tempSign * regs[1],
            SystemTemperatureF = tempFSign * regs[3],
            KeyLocked = regs[11] == 1,
            Protection = protection,
            Regulation = modeRaw switch
            {
                0 => RegulationMode.ConstantVoltage,
                1 => RegulationMode.ConstantCurrent,
                _ => RegulationMode.Unknown,
            },
            OutputEnabled = regs[14] != 0,
            RawCurrentRange = regs[16],
            CurrentRange = rawRange,
            BatteryConnected = regs[28] != 0,
            BatteryVoltage = regs[29] / 100.0,
            BatteryTemperatureC = batteryC,
            BatteryTemperatureF = batteryFSign * (int)regs[33],
            BatteryAh = ahRaw / 1000.0,
            BatteryWh = whRaw / 1000.0,
        };
    }

    private static int SignFromRegister(ushort value) => value switch
    {
        0 => 1,
        1 => -1,
        _ => 0,
    };
}

public sealed record Preset(
    int Index,
    double Voltage,
    double Current,
    double OverVoltageProtection,
    double OverCurrentProtection,
    int CurrentRange);

public sealed record ProgramStep(
    int Number,
    double Voltage,
    double Current,
    int DelayMilliseconds);

public enum ProgramStepState
{
    Pending,
    Running,
    Completed,
    Stopped,
}

public sealed record ProgramProgress(
    int Cycle,
    int StepIndex,
    ProgramStep Step,
    ProgramStepState State);

public sealed record SampleRecord(
    int ReadNumber,
    DateTimeOffset Timestamp,
    double OutputVoltage,
    double OutputCurrent,
    double OutputPower,
    double InputVoltage,
    double SetVoltage,
    double SetCurrent,
    double SystemTemperatureC,
    RegulationMode Regulation,
    ProtectionState Protection,
    bool OutputEnabled,
    double BatteryAh,
    double BatteryWh,
    double BatteryVoltage = 0,
    int? BatteryTemperatureC = null,
    bool BatteryConnected = false);

public class RidenProtocolException : Exception
{
    public RidenProtocolException(string message) : base(message) { }
    public RidenProtocolException(string message, Exception innerException) : base(message, innerException) { }
}

public sealed class RidenTimeoutException : RidenProtocolException
{
    public RidenTimeoutException(string message) : base(message) { }
}

public sealed class RidenDeviceException : RidenProtocolException
{
    public RidenDeviceException(byte functionCode, byte exceptionCode)
        : base($"Device rejected function 0x{functionCode:X2} with exception 0x{exceptionCode:X2}.")
    {
        FunctionCode = functionCode;
        ExceptionCode = exceptionCode;
    }

    public byte FunctionCode { get; }
    public byte ExceptionCode { get; }
}

public sealed record WireLogEntry(DateTimeOffset Timestamp, bool IsTransmit, byte[] Data);
