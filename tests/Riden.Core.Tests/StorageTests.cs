using Riden.Core.Models;
using Riden.Core.Storage;

namespace Riden.Core.Tests;

public class StorageTests
{
    [Fact]
    public void Samples_CsvRoundTripContainsInvariantNumbers()
    {
        var samples = new[]
        {
            new SampleRecord(1, new DateTimeOffset(2026, 12, 20, 20, 1, 2, TimeSpan.FromHours(-5)),
                5.123, 0.4567, 2.34, 24.05, 5.123, 0.4567, 28.0,
                RegulationMode.ConstantVoltage, ProtectionState.Normal, true, 0.123, 0.631),
        };
        using var writer = new StringWriter();
        CsvExporter.WriteSamples(writer, samples);
        var csv = writer.ToString();
        Assert.Contains("ReadNumber,Timestamp,SetVoltage_V", csv);
        Assert.Contains("5.1230,0.4567,5.1230,0.4567,2.3400,24.05,28,ConstantVoltage", csv);
        Assert.DoesNotContain("CurrentCulture", csv, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProgramCsv_RoundTrips()
    {
        ProgramStep[] steps =
        [
            new(1, 5.0, 0.5, 1500),
            new(2, 12.5, 1.25, 250),
            new(3, 24.0, 2.0, 3000),
        ];
        using var writer = new StringWriter();
        CsvExporter.WriteProgram(writer, steps);
        using var reader = new StringReader(writer.ToString());
        var parsed = CsvExporter.ReadProgram(reader);
        Assert.Equal(steps.Length, parsed.Count);
        Assert.Equal(steps[1].Voltage, parsed[1].Voltage, 4);
        Assert.Equal(steps[1].Current, parsed[1].Current, 4);
        Assert.Equal(steps[1].DelayMilliseconds, parsed[1].DelayMilliseconds);
    }
}
