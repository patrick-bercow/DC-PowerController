namespace Riden.Core.Protocol;

/// <summary>CRC-16/MODBUS (poly 0xA001, init 0xFFFF), as used by RD-series Modbus RTU frames.</summary>
public static class Crc16
{
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    public static bool IsValid(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4) return false;
        var expected = Compute(frame[..^2]);
        return frame[^2] == (byte)(expected & 0xFF) && frame[^1] == (byte)(expected >> 8);
    }
}
