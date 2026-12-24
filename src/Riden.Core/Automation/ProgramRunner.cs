using Riden.Core.Models;
using Riden.Core.Protocol;

namespace Riden.Core.Automation;

public sealed class PauseGate
{
    private readonly object _gate = new();
    private TaskCompletionSource _resume = CompletedSource();
    private bool _isPaused;

    public bool IsPaused
    {
        get { lock (_gate) return _isPaused; }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_isPaused) return;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _isPaused = true;
        }
    }

    public void Resume()
    {
        TaskCompletionSource? source = null;
        lock (_gate)
        {
            if (!_isPaused) return;
            _isPaused = false;
            source = _resume;
        }
        source?.TrySetResult();
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_gate) task = _resume.Task;
        return task.WaitAsync(cancellationToken);
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}

/// <summary>Runs a list of voltage/current/dwell steps through the real client protocol.</summary>
public sealed class ProgramRunner
{
    private readonly RidenClient _client;

    public ProgramRunner(RidenClient client)
    {
        _client = client;
    }

    public async Task RunAsync(
        IReadOnlyList<ProgramStep> steps,
        int cycles,
        PauseGate pauseGate,
        Func<ProgramProgress, Task>? onProgress,
        CancellationToken cancellationToken)
    {
        if (steps.Count == 0) throw new ArgumentException("至少需要一个输出步骤。", nameof(steps));
        cycles = Math.Clamp(cycles, 1, 9999);

        var currentIndex = -1;
        var currentCycle = 0;
        try
        {
            await Task.Run(() => _client.SetOutputEnabled(true), cancellationToken).ConfigureAwait(false);
            for (currentCycle = 1; currentCycle <= cycles; currentCycle++)
            {
                for (currentIndex = 0; currentIndex < steps.Count; currentIndex++)
                {
                    await pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    var step = steps[currentIndex];
                    if (onProgress is not null)
                        await onProgress(new ProgramProgress(currentCycle, currentIndex, step, ProgramStepState.Running)).ConfigureAwait(false);

                    await Task.Run(() => _client.SetVoltageCurrent(step.Voltage, step.Current), cancellationToken).ConfigureAwait(false);
                    await DelayRespectingPauseAsync(step.DelayMilliseconds, pauseGate, cancellationToken).ConfigureAwait(false);

                    if (onProgress is not null)
                        await onProgress(new ProgramProgress(currentCycle, currentIndex, step, ProgramStepState.Completed)).ConfigureAwait(false);
                }
            }

            await Task.Run(() => _client.SetOutputEnabled(false), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (onProgress is not null && currentIndex >= 0 && currentIndex < steps.Count)
                await onProgress(new ProgramProgress(Math.Max(1, currentCycle), currentIndex, steps[currentIndex], ProgramStepState.Stopped)).ConfigureAwait(false);
            try { await Task.Run(() => _client.SetOutputEnabled(false)).ConfigureAwait(false); } catch { /* preserve cancellation */ }
            throw;
        }
        catch
        {
            try { await Task.Run(() => _client.SetOutputEnabled(false)).ConfigureAwait(false); } catch { /* preserve original error */ }
            throw;
        }
    }

    private static async Task DelayRespectingPauseAsync(int delayMilliseconds, PauseGate pauseGate, CancellationToken cancellationToken)
    {
        var remaining = Math.Max(0, delayMilliseconds);
        while (remaining > 0)
        {
            await pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            var slice = Math.Min(remaining, 50);
            await Task.Delay(slice, cancellationToken).ConfigureAwait(false);
            if (!pauseGate.IsPaused) remaining -= slice;
        }
    }
}
