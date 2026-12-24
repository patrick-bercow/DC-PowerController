using Riden.Core.Protocol;

namespace Riden.Core.Simulation;

/// <summary>In-process serial transport connected to a <see cref="RidenSimulator"/>.</summary>
public sealed class SimulatedTransport : ISerialTransport
{
    private readonly RidenSimulator _simulator;
    private readonly object _gate = new();
    private readonly Queue<byte> _output = new();
    private readonly List<byte> _input = new();
    private bool _isOpen;

    public SimulatedTransport(RidenSimulator simulator)
    {
        _simulator = simulator;
    }

    public bool IsOpen
    {
        get { lock (_gate) return _isOpen; }
    }

    public void Open(string portName, int baudRate)
    {
        lock (_gate)
        {
            _isOpen = true;
            _output.Clear();
            _input.Clear();
        }
    }

    public void Close()
    {
        lock (_gate) _isOpen = false;
    }

    public void DiscardBuffers()
    {
        lock (_gate)
        {
            _output.Clear();
            _input.Clear();
        }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        List<byte[]> responses = [];
        lock (_gate)
        {
            if (!_isOpen) throw new InvalidOperationException("Simulated transport is not open.");
            for (var i = 0; i < count; i++) _input.Add(buffer[offset + i]);

            while (RidenProtocol.TryExtractRequestFrame(_input, out var request, out var consumed))
            {
                _input.RemoveRange(0, consumed);
                var response = _simulator.HandleRequest(request);
                if (response is not null) responses.Add(response);
            }

            // Text probes such as "queryd\r\n" are intentionally ignored by the simulator.
            if (_input.Count > 256) _input.RemoveRange(0, _input.Count - 128);

            foreach (var response in responses)
                foreach (var b in response) _output.Enqueue(b);
            if (responses.Count > 0) Monitor.PulseAll(_gate);
        }
    }

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        lock (_gate)
        {
            if (!_isOpen) return 0;
            if (_output.Count == 0 && timeoutMs > 0)
                Monitor.Wait(_gate, Math.Max(1, timeoutMs));
            var read = 0;
            while (read < count && _output.Count > 0)
                buffer[offset + read++] = _output.Dequeue();
            return read;
        }
    }

    public void Dispose() => Close();
}
