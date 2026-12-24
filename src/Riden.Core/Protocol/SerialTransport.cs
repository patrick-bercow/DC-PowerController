using System.IO.Ports;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Riden.Core.Protocol;

public interface ISerialTransport : IDisposable
{
    bool IsOpen { get; }
    void Open(string portName, int baudRate);
    void Close();
    void DiscardBuffers();
    void Write(byte[] buffer, int offset, int count);
    int Read(byte[] buffer, int offset, int count, int timeoutMs);
}

public sealed class SerialPortTransport : ISerialTransport
{
    private SerialPort? _port;

    public bool IsOpen => _port?.IsOpen == true;

    public void Open(string portName, int baudRate)
    {
        Close();
        var port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
            ReadTimeout = 500,
            WriteTimeout = 2000,
            ReadBufferSize = 4096,
            WriteBufferSize = 2048,
            Encoding = System.Text.Encoding.ASCII,
        };
        port.Open();
        _port = port;
    }

    public void Close()
    {
        var port = _port;
        _port = null;
        if (port is null) return;
        try { if (port.IsOpen) port.Close(); } catch { /* best effort on disconnect */ }
        port.Dispose();
    }

    public void DiscardBuffers()
    {
        var port = _port;
        if (port?.IsOpen != true) return;
        try { port.DiscardInBuffer(); } catch { }
        try { port.DiscardOutBuffer(); } catch { }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        var port = _port ?? throw new InvalidOperationException("The serial port is not open.");
        port.Write(buffer, offset, count);
    }

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        var port = _port ?? throw new InvalidOperationException("The serial port is not open.");
        port.ReadTimeout = Math.Max(1, timeoutMs);
        try
        {
            return port.Read(buffer, offset, count);
        }
        catch (TimeoutException)
        {
            return 0;
        }
    }

    public void Dispose() => Close();
}

public static class SerialPortCatalog
{
    public static string[] GetPortNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var name in SerialPort.GetPortNames())
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
        }
        catch { /* fall through to the Windows registry */ }
        if (OperatingSystem.IsWindows())
        {
            try { AddRegistryPorts(names); }
            catch { /* enumeration is best effort */ }
        }
        return names.OrderBy(PortNumber).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static void AddRegistryPorts(HashSet<string> names)
    {
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            .OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (key is null) return;
        foreach (var valueName in key.GetValueNames())
        {
            if (key.GetValue(valueName) is string name && !string.IsNullOrWhiteSpace(name))
                names.Add(name.Trim());
        }
    }

    private static int PortNumber(string name)
    {
        var digits = new string(name.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : int.MaxValue;
    }
}
