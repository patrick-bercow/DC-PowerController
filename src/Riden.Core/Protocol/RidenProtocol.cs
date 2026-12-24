using System.Globalization;
using Riden.Core.Models;

namespace Riden.Core.Protocol;

public static class RidenPacket
{
    public const byte ReadHoldingRegisters = 0x03;
    public const byte WriteSingleRegister = 0x06;
    public const byte WriteMultipleRegisters = 0x10;

    public const ushort DeviceInfoStart = 0;
    public const ushort DeviceInfoCount = 4;
    public const ushort StatusStart = 4;
    public const ushort StatusCount = 38;
    public const ushort SetVoltageRegister = 8;
    public const ushort SetCurrentRegister = 9;
    public const ushort OutputRegister = 18;
    public const ushort SelectedPresetRegister = 19;
    public const ushort CurrentRangeRegister = 20;
    public const ushort ClockStartRegister = 48;
    public const ushort ClockRegisterCount = 6;
    public const ushort BrightnessRegister = 72;
    public const ushort PresetMemoryStart = 80;
    public const int PresetCount = 9;
}

public sealed record HandshakeData(int ProductId, uint SerialNumber, int FirmwareRaw)
{
    public string SerialText => SerialNumber.ToString("D8", CultureInfo.InvariantCulture);
    public double FirmwareVersion => FirmwareRaw / 100.0;
    public string FirmwareText => "V" + FirmwareVersion.ToString("F2", CultureInfo.InvariantCulture);
}

public static class RidenProtocol
{
    public static byte[] BuildReadHoldingRegistersRequest(byte address, ushort start, ushort quantity)
    {
        if (quantity is 0 or > 125) throw new ArgumentOutOfRangeException(nameof(quantity));
        return WithCrc([address, RidenPacket.ReadHoldingRegisters, Hi(start), Lo(start), Hi(quantity), Lo(quantity)]);
    }

    public static byte[] BuildWriteSingleRegisterRequest(byte address, ushort register, ushort value)
        => WithCrc([address, RidenPacket.WriteSingleRegister, Hi(register), Lo(register), Hi(value), Lo(value)]);

    public static byte[] BuildWriteMultipleRegistersRequest(byte address, ushort start, IReadOnlyList<ushort> values)
    {
        if (values.Count is 0 or > 123) throw new ArgumentOutOfRangeException(nameof(values));
        var payload = new byte[7 + values.Count * 2];
        payload[0] = address;
        payload[1] = RidenPacket.WriteMultipleRegisters;
        payload[2] = Hi(start);
        payload[3] = Lo(start);
        payload[4] = Hi((ushort)values.Count);
        payload[5] = Lo((ushort)values.Count);
        payload[6] = (byte)(values.Count * 2);
        for (var i = 0; i < values.Count; i++)
        {
            payload[7 + i * 2] = Hi(values[i]);
            payload[8 + i * 2] = Lo(values[i]);
        }
        return WithCrc(payload);
    }

    public static byte[] BuildReadResponse(byte address, IReadOnlyList<ushort> values)
    {
        if (values.Count > 125) throw new ArgumentOutOfRangeException(nameof(values));
        var payload = new byte[3 + values.Count * 2];
        payload[0] = address;
        payload[1] = RidenPacket.ReadHoldingRegisters;
        payload[2] = (byte)(values.Count * 2);
        for (var i = 0; i < values.Count; i++)
        {
            payload[3 + i * 2] = Hi(values[i]);
            payload[4 + i * 2] = Lo(values[i]);
        }
        return WithCrc(payload);
    }

    public static byte[] BuildWriteSingleResponse(byte address, ushort register, ushort value)
        => BuildWriteSingleRegisterRequest(address, register, value);

    public static byte[] BuildWriteMultipleResponse(byte address, ushort start, ushort quantity)
        => WithCrc([address, RidenPacket.WriteMultipleRegisters, Hi(start), Lo(start), Hi(quantity), Lo(quantity)]);

    public static byte[] BuildExceptionResponse(byte address, byte function, byte exception)
        => WithCrc([address, (byte)(function | 0x80), exception]);

    public static byte[] WithCrc(ReadOnlySpan<byte> payload)
    {
        var frame = new byte[payload.Length + 2];
        payload.CopyTo(frame);
        var crc = Crc16.Compute(payload);
        frame[^2] = (byte)(crc & 0xFF);
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }

    /// <summary>
    /// Extract the first complete, CRC-valid Modbus RTU frame from a stream buffer.
    /// Leading noise is skipped. On success, bytesConsumed includes the noise and the frame.
    /// </summary>
    public static bool TryExtractFrame(IList<byte> buffer, out byte[] frame, out int bytesConsumed)
    {
        for (var start = 0; start < buffer.Count; start++)
        {
            int totalLength;
            if (start + 2 > buffer.Count) break;
            var fc = buffer[start + 1];

            if ((fc & 0x80) != 0)
            {
                totalLength = 5;
            }
            else if (fc == RidenPacket.ReadHoldingRegisters)
            {
                if (start + 3 > buffer.Count) break;
                totalLength = 5 + buffer[start + 2];
                if (totalLength < 7) continue;
            }
            else if (fc is RidenPacket.WriteSingleRegister or RidenPacket.WriteMultipleRegisters)
            {
                totalLength = 8;
            }
            else
            {
                continue;
            }

            if (start + totalLength > buffer.Count)
                break;

            var candidate = new byte[totalLength];
            for (var i = 0; i < totalLength; i++) candidate[i] = buffer[start + i];
            if (!Crc16.IsValid(candidate))
                continue;

            frame = candidate;
            bytesConsumed = start + totalLength;
            return true;
        }

        frame = [];
        bytesConsumed = 0;
        return false;
    }

    /// <summary>Extract a complete Modbus RTU request from a stream, including variable-length FC16 requests.</summary>
    public static bool TryExtractRequestFrame(IList<byte> buffer, out byte[] frame, out int bytesConsumed)
    {
        for (var start = 0; start < buffer.Count; start++)
        {
            if (start + 2 > buffer.Count) break;
            var fc = buffer[start + 1];
            int totalLength;
            if (fc == RidenPacket.ReadHoldingRegisters)
            {
                totalLength = 8;
            }
            else if (fc == RidenPacket.WriteSingleRegister)
            {
                totalLength = 8;
            }
            else if (fc == RidenPacket.WriteMultipleRegisters)
            {
                if (start + 7 > buffer.Count) break;
                totalLength = 9 + buffer[start + 6];
                if (totalLength < 11) continue;
            }
            else
            {
                continue;
            }

            if (start + totalLength > buffer.Count) break;
            var candidate = new byte[totalLength];
            for (var i = 0; i < totalLength; i++) candidate[i] = buffer[start + i];
            if (buffer[start] == 0 || !Crc16.IsValid(candidate))
                continue;

            frame = candidate;
            bytesConsumed = start + totalLength;
            return true;
        }

        frame = [];
        bytesConsumed = 0;
        return false;
    }

    public static HandshakeData ParseHandshake(byte[] frame, byte expectedAddress)
    {
        EnsureResponse(frame, expectedAddress, RidenPacket.ReadHoldingRegisters, 13);
        if (frame[2] != 8) throw new RidenProtocolException("Handshake response has an unexpected byte count.");
        var productId = (frame[3] << 8) | frame[4];
        var serial = ((uint)frame[5] << 24) | ((uint)frame[6] << 16) | ((uint)frame[7] << 8) | frame[8];
        var firmware = (frame[9] << 8) | frame[10];
        return new HandshakeData(productId, serial, firmware);
    }

    public static ushort[] ParseRegisterResponse(byte[] frame, byte expectedAddress, ushort? expectedCount = null)
    {
        EnsureResponse(frame, expectedAddress, RidenPacket.ReadHoldingRegisters);
        if (frame.Length < 5) throw new RidenProtocolException("Register response is too short.");
        if (frame[2] % 2 != 0 || frame.Length != frame[2] + 5)
            throw new RidenProtocolException("Register response byte count does not match the frame length.");
        var count = frame[2] / 2;
        if (expectedCount.HasValue && count != expectedCount.Value)
            throw new RidenProtocolException($"Expected {expectedCount.Value} registers but received {count}.");
        var values = new ushort[count];
        for (var i = 0; i < count; i++)
            values[i] = (ushort)((frame[3 + i * 2] << 8) | frame[4 + i * 2]);
        return values;
    }

    public static void ValidateWriteResponse(byte[] frame, byte expectedAddress, byte function, ushort start, ushort quantityOrValue)
    {
        if (frame.Length == 5 && frame[1] == (byte)(function | 0x80))
        {
            if (frame[0] != expectedAddress) throw new RidenProtocolException("Unexpected slave address in exception response.");
            throw new RidenDeviceException(function, frame[2]);
        }

        EnsureResponse(frame, expectedAddress, function, 8);
        var register = (ushort)((frame[2] << 8) | frame[3]);
        var value = (ushort)((frame[4] << 8) | frame[5]);
        if (register != start || value != quantityOrValue)
            throw new RidenProtocolException("Write acknowledgement does not match the request.");
    }

    public static void EnsureNotException(byte[] frame, byte expectedAddress)
    {
        if (frame.Length == 5 && (frame[1] & 0x80) != 0)
        {
            if (frame[0] != expectedAddress) throw new RidenProtocolException("Unexpected slave address in exception response.");
            throw new RidenDeviceException((byte)(frame[1] & 0x7F), frame[2]);
        }
    }

    private static void EnsureResponse(byte[] frame, byte expectedAddress, byte function, int? exactLength = null)
    {
        if (frame.Length < 5 || !Crc16.IsValid(frame))
            throw new RidenProtocolException("Invalid or incomplete Modbus response.");
        EnsureNotException(frame, expectedAddress);
        if (frame[0] != expectedAddress || frame[1] != function)
            throw new RidenProtocolException("Response address or function does not match the request.");
        if (exactLength.HasValue && frame.Length != exactLength.Value)
            throw new RidenProtocolException($"Expected a {exactLength.Value}-byte response but received {frame.Length} bytes.");
    }

    private static byte Hi(int value) => (byte)((value >> 8) & 0xFF);
    private static byte Lo(int value) => (byte)(value & 0xFF);
}
