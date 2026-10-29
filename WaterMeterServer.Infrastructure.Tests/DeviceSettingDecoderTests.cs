using System.Text.Json;
using WaterMeterServer.Application.Services;

namespace WaterMeterServer.Infrastructure.Tests;

public sealed class DeviceSettingDecoderTests
{
    [Fact]
    public void EveryReadableConfigurationObjectInTheV03CatalogHasADecoderFixture()
    {
        var fixtures = new Dictionary<ushort, byte[]>
        {
            [0x0002] = [0x26, 0x10, 0x29, 0x12, 0x34, 0x56],
            [0x2007] = [.. "192.0.2.1"u8.ToArray(), .. new byte[7], 0x1F, 0x90],
            [0x70B6] = [0, 1],
            [0xB055] = [30],
            [0xB061] = [1, 0x09, 0x30],
            [0x70C0] = [0x03, 0x10, 0x02, 0x11, 0x01, 0x04, 6],
            [0x70DA] = [1],
            [0x200E] = [0, 3],
            [0x0016] = Enumerable.Repeat((byte)'1', 15).ToArray(),
            [0xA013] = Enumerable.Repeat((byte)'2', 15).ToArray(),
            [0x200A] = Enumerable.Repeat((byte)'3', 20).ToArray(),
            [0x2012] = Enumerable.Repeat((byte)'a', 32).ToArray()
        };
        var configurationIds = fixtures.Keys.ToHashSet();
        var readableConfigurationCatalogIds = CommandObjectCatalog.Objects
            .Where(item => configurationIds.Contains(item.Id) &&
                           item.Modes.Split(',').Contains("read", StringComparer.Ordinal))
            .Select(item => item.Id)
            .ToHashSet();

        Assert.Equal(configurationIds, readableConfigurationCatalogIds);
        foreach (var (objectId, payload) in fixtures)
            Assert.True(DeviceSettingDecoder.TryDecode(objectId, payload, out _),
                $"Expected decoder for readable configuration object 0x{objectId:X4}.");
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(120)]
    public void DecodesDocumentedFreezeIntervals(int minutes)
    {
        Assert.True(DeviceSettingDecoder.TryDecode(0xB055, [(byte)minutes], out var decoded));
        Assert.Equal("minutes", decoded!.ValueType);
        using var json = JsonDocument.Parse(decoded.ValueJson);
        Assert.Equal(minutes, json.RootElement.GetProperty("minutes").GetInt32());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(255)]
    public void RejectsOutOfRangeValveStates(byte value) =>
        Assert.False(DeviceSettingDecoder.TryDecode(0x70DA, [value], out _));

    [Fact]
    public void DoesNotCacheSecurityKey()
    {
        Assert.False(DeviceSettingDecoder.TryDecode(0x0067, new byte[16], out _));
    }

    [Fact]
    public void PreservesReservedSafetyMaskBitsWithoutGivingThemMeaning()
    {
        Assert.True(DeviceSettingDecoder.TryDecode(0x70B6, [0x80, 0x01], out var decoded));
        using var json = JsonDocument.Parse(decoded!.ValueJson);
        Assert.Equal("0x8001", json.RootElement.GetProperty("mask").GetString());
        Assert.Equal("0x8000", json.RootElement.GetProperty("reservedBits").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("enabledActions").GetArrayLength());
    }

    [Fact]
    public void DoesNotInventIntervalUnitForUploadSchedule()
    {
        Assert.True(DeviceSettingDecoder.TryDecode(0xB061, [7, 0x09, 0x30], out var decoded));
        using var json = JsonDocument.Parse(decoded!.ValueJson);
        Assert.Equal(7, json.RootElement.GetProperty("intervalCode").GetInt32());
        Assert.Equal("09:30", json.RootElement.GetProperty("startTime").GetString());
        Assert.False(json.RootElement.TryGetProperty("intervalMinutes", out _));
    }

    [Fact]
    public void RejectsInvalidBcdClockInsteadOfSubstitutingCurrentTime()
    {
        Assert.False(DeviceSettingDecoder.TryDecode(0x0002, [0x26, 0x1A, 0x01, 0, 0, 0], out _));
    }
}
