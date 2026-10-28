using System.Buffers;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class MeterProtocolAdapterRegistryTests
{
    private const string AesKey = "676F6C64636172643030323530323533";

    [Fact]
    public void Registry_resolves_the_current_electromagnetic_profile()
    {
        var adapter = CreateAdapter();
        var registry = new MeterProtocolAdapterRegistry([adapter]);

        var resolved = registry.GetRequired(IranianElectromagneticV03Adapter.ProfileCode);

        Assert.Same(adapter, resolved);
        Assert.Same(adapter.FrameParser, resolved.FrameParser);
        Assert.Same(adapter.FrameBuilder, resolved.FrameBuilder);
    }

    [Fact]
    public void Registry_rejects_profiles_without_an_adapter()
    {
        var registry = new MeterProtocolAdapterRegistry([CreateAdapter()]);

        var exception = Assert.Throws<InvalidOperationException>(() => registry.GetRequired("future-ultrasonic-v1"));

        Assert.Contains("future-ultrasonic-v1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registry_rejects_duplicate_profile_registration()
    {
        var first = CreateAdapter();
        var second = CreateAdapter();

        var exception = Assert.Throws<ArgumentException>(() =>
            new MeterProtocolAdapterRegistry([first, second]));

        Assert.Contains(IranianElectromagneticV03Adapter.ProfileCode, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registered_parser_preserves_the_official_handshake_vector()
    {
        const string frameHex = "680500003A01017EDFFC051800D1BA253D8199ABB21EDC11CD2B2D8E03FBB8F45B7815CA66C7077E28404F0B9FA99503CEE6EE31696BDAE34416";
        var registered = new MeterProtocolAdapterRegistry([CreateAdapter()])
            .GetRequired(IranianElectromagneticV03Adapter.ProfileCode).FrameParser;
        var legacy = new FrameParser(new AesCryptoService(AesKey));
        var registeredInput = new ReadOnlySequence<byte>(Convert.FromHexString(frameHex));
        var legacyInput = new ReadOnlySequence<byte>(Convert.FromHexString(frameHex));

        Assert.True(registered.TryParse(ref registeredInput, out var registeredFrame, out var registeredRaw));
        Assert.True(legacy.TryParse(ref legacyInput, out var legacyFrame, out var legacyRaw));

        Assert.NotNull(registeredFrame);
        Assert.NotNull(legacyFrame);
        Assert.Equal(legacyFrame.Type, registeredFrame.Type);
        Assert.Equal(legacyFrame.Version, registeredFrame.Version);
        Assert.Equal(legacyFrame.Mid, registeredFrame.Mid);
        Assert.Equal(legacyFrame.ControlCode, registeredFrame.ControlCode);
        Assert.Equal(legacyFrame.DecryptedData, registeredFrame.DecryptedData);
        Assert.Equal(legacyRaw, registeredRaw);
        Assert.Equal(
            "09020C0000000000010000000000000000000000010001010007290002605301000201050000000600",
            Convert.ToHexString(registeredFrame.DecryptedData));
    }

    [Fact]
    public void Registered_builder_preserves_the_official_firmware_request_vector()
    {
        var registered = new MeterProtocolAdapterRegistry([CreateAdapter()])
            .GetRequired(IranianElectromagneticV03Adapter.ProfileCode).FrameBuilder;
        IProtocolBuilder legacy = new ProtocolBuilder(new AesCryptoService(AesKey));

        var registeredPacket = registered.BuildWriteFirmwareRequest(
            0x9FD1A793, 0x02, 0x0001, 0x0000, "02605301", "02605302");
        var legacyPacket = legacy.BuildWriteFirmwareRequest(
            0x9FD1A793, 0x02, 0x0001, 0x0000, "02605301", "02605302");

        Assert.Equal(legacyPacket, registeredPacket);
        Assert.Equal(
            "680400002A0202BB09B702A689EB9C11CC392CFFE7AD035C6F543A65342F8E7AF47EF0E5A10335ACEC16",
            Convert.ToHexString(registeredPacket));
    }

    private static IranianElectromagneticV03Adapter CreateAdapter()
    {
        var crypto = new AesCryptoService(AesKey);
        return new IranianElectromagneticV03Adapter(
            new FrameParser(crypto), new ProtocolBuilder(crypto));
    }
}
