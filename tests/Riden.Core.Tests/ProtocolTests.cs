using Riden.Core.Models;
using Riden.Core.Protocol;

namespace Riden.Core.Tests;

public class ProtocolTests
{
    [Fact]
    public void Crc16_MatchesKnownReferenceCommands()
    {
        byte[] handshake = [1, 3, 0, 0, 0, 4, 0, 0];
        byte[] status = [1, 3, 0, 4, 0, 38, 0, 0];
        byte[] outputOn = [1, 6, 0, 18, 0, 1, 0, 0];

        var h = RidenProtocol.BuildReadHoldingRegistersRequest(1, 0, 4);
        var s = RidenProtocol.BuildReadHoldingRegistersRequest(1, 4, 38);
        var o = RidenProtocol.BuildWriteSingleRegisterRequest(1, 18, 1);

        Assert.Equal(0x0944, Crc16.Compute(handshake.AsSpan(0, 6)));
        Assert.Equal(0xD185, Crc16.Compute(status.AsSpan(0, 6)));
        Assert.Equal(0x0FE8, Crc16.Compute(outputOn.AsSpan(0, 6)));
        Assert.Equal([1, 3, 0, 0, 0, 4, 0x44, 0x09], h);
        Assert.Equal([1, 3, 0, 4, 0, 38, 0x85, 0xD1], s);
        Assert.Equal([1, 6, 0, 18, 0, 1, 0xE8, 0x0F], o);
        Assert.True(Crc16.IsValid(h));
    }

    [Fact]
    public void ProductCatalog_IdentifiesRd6012P_WithTwoCurrentRanges()
    {
        var product = ProductCatalog.FindByProductId(60125);
        Assert.NotNull(product);
        Assert.Equal("RD6012P", product!.Name);
        Assert.Equal(3, product.VoltageDecimals);
        Assert.Equal(3, product.CurrentDecimalsFor(1));
        Assert.Equal(4, product.CurrentDecimalsFor(0));
        Assert.Equal(12.1, product.MaxCurrentFor(1));
        Assert.Equal(6.1, product.MaxCurrentFor(0));
        Assert.Equal(61.0, product.MaxVoltage);
        Assert.Equal("05.000", product.FormatVoltage(5));
        Assert.Equal("0.5000", product.FormatCurrent(0.5, 0));
    }

    [Fact]
    public void Handshake_RoundTrips_ModelSerialAndFirmware()
    {
        var frame = RidenProtocol.BuildReadResponse(1,
        [
            60125,
            (ushort)(60120001u >> 16),
            (ushort)(60120001u & 0xFFFF),
            119,
        ]);
        var handshake = RidenProtocol.ParseHandshake(frame, 1);
        Assert.Equal(60125, handshake.ProductId);
        Assert.Equal("60120001", handshake.SerialText);
        Assert.Equal(1.19, handshake.FirmwareVersion, 3);
    }

    [Fact]
    public void FrameExtractor_HandlesNoiseFragmentsAndMultipleFrames()
    {
        var response = RidenProtocol.BuildReadResponse(1, [5000, 1000]);
        var buffer = new List<byte>([0x71, 0x75, 0x65, 0x72, 0x79]); // "query" noise
        buffer.AddRange(response);
        buffer.AddRange(response);

        var first = RidenProtocol.TryExtractFrame(buffer, out var frame1, out var consumed1);
        Assert.True(first);
        Assert.Equal(response, frame1);
        Assert.Equal(5 + response.Length, consumed1);

        buffer.RemoveRange(0, consumed1);
        Assert.True(RidenProtocol.TryExtractFrame(buffer, out var frame2, out _));
        Assert.Equal(response, frame2);

        // A partial stream must not yield a frame.
        var partial = response.Take(response.Length - 1).ToList();
        Assert.False(RidenProtocol.TryExtractFrame(partial, out _, out _));
    }

    [Fact]
    public void RequestExtractor_ReadsVariableLengthWriteMultipleFrame()
    {
        var request = RidenProtocol.BuildWriteMultipleRegistersRequest(1, 8, [12345, 2500]);
        var buffer = new List<byte> { 0x41, 0x42 };
        buffer.AddRange(request);
        Assert.True(RidenProtocol.TryExtractRequestFrame(buffer, out var extracted, out var consumed));
        Assert.Equal(request, extracted);
        Assert.Equal(buffer.Count, consumed);
    }

    [Fact]
    public void Status_DecodesAllRd6012PFields()
    {
        var spec = ProductCatalog.FindByModelId("60125")!;
        var info = new DeviceInfo(1, 60125, spec, "60120001", 119, 1.19, "V1.19", 2);
        var regs = new ushort[38];
        regs[0] = 0; regs[1] = 33;
        regs[2] = 0; regs[3] = 91;
        regs[4] = 5000;   // 5.000 V
        regs[5] = 61000;  // 6.1000 A in 6 A range
        regs[6] = 4900;
        regs[7] = 25000;  // 2.5000 A
        regs[8] = 1; regs[9] = 56964;   // 122.500 W (32-bit raw = 122500)
        regs[10] = 2350;  // 23.50 V
        regs[11] = 0;
        regs[12] = 1;     // OVP
        regs[13] = 1;     // CC
        regs[14] = 1;
        regs[16] = 0;     // 6 A range
        regs[28] = 1; regs[29] = 1260;
        regs[30] = 1; regs[31] = 5; // -5 C
        regs[32] = 0; regs[33] = 86;
        regs[34] = 0; regs[35] = 1234; // 1.234 Ah
        regs[36] = 1; regs[37] = 0;    // 65.536 Wh

        var status = DeviceStatus.FromRegisters(info, regs,
            new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(5.000, status.SetVoltage, 6);
        Assert.Equal(6.1, status.SetCurrent, 6);
        Assert.Equal(4.9, status.OutputVoltage, 6);
        Assert.Equal(2.5, status.OutputCurrent, 6);
        Assert.Equal(122.5, status.OutputPower, 6);
        Assert.Equal(23.5, status.InputVoltage, 6);
        Assert.Equal(33, status.SystemTemperatureC, 6);
        Assert.Equal(91, status.SystemTemperatureF, 6);
        Assert.Equal(ProtectionState.OverVoltage, status.Protection);
        Assert.Equal(RegulationMode.ConstantCurrent, status.Regulation);
        Assert.True(status.OutputEnabled);
        Assert.Equal(0, status.CurrentRange);
        Assert.Equal(4, status.CurrentDecimals);
        Assert.True(status.BatteryConnected);
        Assert.Equal(-5, status.BatteryTemperatureC);
        Assert.Equal(1.234, status.BatteryAh, 6);
        Assert.Equal(65.536, status.BatteryWh, 6);
        Assert.Equal("04.900", status.OutputVoltageText);
        Assert.Equal("2.5000", status.OutputCurrentText);
    }

    [Fact]
    public void ExceptionResponse_IsSurfacedAsDeviceException()
    {
        var frame = RidenProtocol.BuildExceptionResponse(1, 3, 2);
        var ex = Assert.Throws<RidenDeviceException>(() => RidenProtocol.ParseRegisterResponse(frame, 1));
        Assert.Equal(3, ex.FunctionCode);
        Assert.Equal(2, ex.ExceptionCode);
    }
}
