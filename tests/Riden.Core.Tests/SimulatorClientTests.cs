using Riden.Core.Automation;
using Riden.Core.Models;
using Riden.Core.Protocol;
using Riden.Core.Simulation;

namespace Riden.Core.Tests;

public class SimulatorClientTests
{
    private static (RidenSimulator Sim, RidenClient Client) CreateConnected()
    {
        var sim = new RidenSimulator();
        var transport = new SimulatedTransport(sim);
        var client = new RidenClient(transport, ownsTransport: true);
        var info = client.Connect("SIM-RD6012P", 115200, 1, simulated: true);
        Assert.Equal("RD6012P", info.Product.Name);
        return (sim, client);
    }

    [Fact]
    public void Connect_ReadsIdentityAndBrightness()
    {
        var (_, client) = CreateConnected();
        using (client)
        {
            Assert.NotNull(client.Device);
            Assert.Equal(60125, client.Device!.ProductId);
            Assert.Equal("60120001", client.Device.SerialNumber);
            Assert.Equal("V1.19", client.Device.FirmwareText);
            Assert.Equal(2, client.Device.Brightness);
            Assert.True(client.Device.IsSimulated);
        }
    }

    [Fact]
    public void StatusPolling_SeesSettingsAndOutputDynamics()
    {
        var (sim, client) = CreateConnected();
        using (client)
        {
            var initial = client.ReadStatus();
            Assert.False(initial.OutputEnabled);
            Assert.Equal(5.0, initial.SetVoltage, 3);
            Assert.Equal(1.0, initial.SetCurrent, 3);

            client.SetVoltageCurrent(12.345, 2.5);
            client.SetOutputEnabled(true);
            sim.Advance(TimeSpan.FromSeconds(1));

            var cv = client.ReadStatus();
            Assert.True(cv.OutputEnabled);
            Assert.Equal(12.345, cv.SetVoltage, 3);
            Assert.Equal(2.5, cv.SetCurrent, 3);
            Assert.Equal(12.345, cv.OutputVoltage, 2);
            Assert.Equal(1.2345, cv.OutputCurrent, 3);
            Assert.Equal(RegulationMode.ConstantVoltage, cv.Regulation);
            Assert.InRange(cv.OutputPower, 15.2, 15.3);

            client.SetCurrent(0.5);
            sim.Advance(TimeSpan.FromSeconds(1));
            var cc = client.ReadStatus();
            Assert.Equal(0.5, cc.SetCurrent, 3);
            Assert.Equal(0.5, cc.OutputCurrent, 2);
            Assert.Equal(5.0, cc.OutputVoltage, 2);
            Assert.Equal(RegulationMode.ConstantCurrent, cc.Regulation);

            client.SetOutputEnabled(false);
            sim.Advance(TimeSpan.FromSeconds(1));
            var off = client.ReadStatus();
            Assert.False(off.OutputEnabled);
            Assert.InRange(off.OutputVoltage, 0, 0.01);
            Assert.InRange(off.OutputCurrent, 0, 0.01);
        }
    }

    [Fact]
    public void CurrentRangeSwitch_ChangesResolutionAndLimits()
    {
        var (sim, client) = CreateConnected();
        using (client)
        {
            client.SetCurrentRange(0);
            client.SetVoltageCurrent(10.0, 0.6123);
            client.SetOutputEnabled(true);
            sim.Advance(TimeSpan.FromSeconds(1));
            var status = client.ReadStatus();
            Assert.Equal(0, status.CurrentRange);
            Assert.Equal(4, status.CurrentDecimals);
            Assert.Equal(0.6123, status.SetCurrent, 4);
            Assert.Equal(0.6123, status.OutputCurrent, 3);
            Assert.Equal(6.1, status.Device.Product.MaxCurrentFor(status.CurrentRange));
        }
    }

    [Fact]
    public void CurrentRangeSwitch_PreservesCurrentInAmperes()
    {
        var (_, client) = CreateConnected();
        using (client)
        {
            client.SetVoltageCurrent(10.0, 1.25);
            client.SetCurrentRange(0);
            var low = client.ReadStatus();
            Assert.Equal(1.25, low.SetCurrent, 4);
            client.SetCurrentRange(1);
            var high = client.ReadStatus();
            Assert.Equal(1.25, high.SetCurrent, 3);
        }
    }

    [Fact]
    public void Presets_RoundTripAndApplyThroughProtocol()
    {
        var (sim, client) = CreateConnected();
        using (client)
        {
            var preset = new Preset(2, 24.5, 0.4321, 25.0, 0.5, 0);
            client.WritePreset(preset);
            var read = client.ReadPreset(2);
            Assert.Equal(24.5, read.Voltage, 3);
            Assert.Equal(0.4321, read.Current, 4);
            Assert.Equal(25.0, read.OverVoltageProtection, 3);
            Assert.Equal(0.5, read.OverCurrentProtection, 4);
            Assert.Equal(0, read.CurrentRange);

            client.ApplyPreset(read);
            client.SetOutputEnabled(true);
            sim.Advance(TimeSpan.FromSeconds(1));
            var status = client.ReadStatus();
            Assert.Equal(24.5, status.SetVoltage, 3);
            Assert.Equal(0.4321, status.SetCurrent, 4);
            Assert.Equal(0, status.CurrentRange);
            Assert.Equal(4.321, status.OutputVoltage, 2);
            Assert.Equal(0.4321, status.OutputCurrent, 3);
        }
    }

    [Fact]
    public void BrightnessAndClock_UseObservedRegisters()
    {
        var (sim, client) = CreateConnected();
        using (client)
        {
            client.SetBrightness(5);
            Assert.Equal(5, client.ReadHoldingRegisters(RidenPacket.BrightnessRegister, 1)[0]);
            Assert.Equal(5, client.LastBrightness);

            var when = new DateTime(2026, 12, 20, 21, 8, 7);
            client.SynchronizeClock(when);
            var clock = client.ReadHoldingRegisters(RidenPacket.ClockStartRegister, RidenPacket.ClockRegisterCount);
            Assert.Equal([2026, 12, 20, 21, 8, 7], clock.Select(x => (int)x).ToArray());
            Assert.NotNull(sim.SnapshotHoldingRegisters());
        }
    }

    [Fact]
    public async Task ProgramRunner_SetsEachStepTurnsOutputOnThenOff()
    {
        var (sim, client) = CreateConnected();
        using (client)
        {
            var progress = new List<ProgramProgress>();
            var gate = new PauseGate();
            var runner = new ProgramRunner(client);
            ProgramStep[] steps =
            [
                new(1, 5.0, 0.5, 10),
                new(2, 9.0, 0.7, 10),
            ];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await runner.RunAsync(steps, 1, gate,
                p => { lock (progress) progress.Add(p); return Task.CompletedTask; }, cts.Token);

            Assert.Contains(progress, p => p.State == ProgramStepState.Running && p.StepIndex == 0);
            Assert.Contains(progress, p => p.State == ProgramStepState.Completed && p.StepIndex == 1);
            var status = client.ReadStatus();
            Assert.False(status.OutputEnabled);
            Assert.Equal(9.0, status.SetVoltage, 3);
            Assert.Equal(0.7, status.SetCurrent, 3);
        }
    }

    [Fact]
    public async Task ProgramRunner_CanBeCancelledAndStillTurnsOutputOff()
    {
        var (_, client) = CreateConnected();
        using (client)
        {
            var gate = new PauseGate();
            var runner = new ProgramRunner(client);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(180));
            var task = runner.RunAsync([new ProgramStep(1, 5, 0.5, 5000)], 1, gate, null, cts.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            var status = client.ReadStatus();
            Assert.False(status.OutputEnabled);
        }
    }
}
