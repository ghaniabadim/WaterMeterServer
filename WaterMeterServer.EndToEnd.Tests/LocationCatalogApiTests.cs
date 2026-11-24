using System.Net;
using System.Text.Json;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class LocationCatalogApiTests
{
    [Fact]
    public async Task V2_location_catalog_is_public_cached_and_counties_are_province_scoped()
    {
        string httpBase = Environment.GetEnvironmentVariable("TEST_WORKER_HTTP_BASE_URL")
            ?? throw new InvalidOperationException("TEST_WORKER_HTTP_BASE_URL must identify the isolated test environment.");
        using var client = new HttpClient { BaseAddress = new Uri(httpBase) };

        using var provincesResponse = await client.GetAsync("/api/v2/locations/provinces");
        Assert.Equal(HttpStatusCode.OK, provincesResponse.StatusCode);
        Assert.True(provincesResponse.Headers.CacheControl?.Public == true);
        Assert.Equal(TimeSpan.FromDays(1), provincesResponse.Headers.CacheControl?.MaxAge);
        Assert.Equal("1404", provincesResponse.Headers.GetValues("X-Location-Catalog-Version").Single());
        using var provincesJson = JsonDocument.Parse(await provincesResponse.Content.ReadAsStringAsync());
        Assert.Equal("1404", provincesJson.RootElement.GetProperty("version").GetString());
        Assert.Equal(31, provincesJson.RootElement.GetProperty("items").GetArrayLength());
        Assert.Contains(provincesJson.RootElement.GetProperty("items").EnumerateArray(), province =>
            province.GetProperty("code").GetString() == "00" && province.GetProperty("name").GetString() == "مرکزی");

        using var countiesResponse = await client.GetAsync("/api/v2/locations/provinces/00/counties");
        Assert.Equal(HttpStatusCode.OK, countiesResponse.StatusCode);
        using var countiesJson = JsonDocument.Parse(await countiesResponse.Content.ReadAsStringAsync());
        Assert.Equal("مرکزی", countiesJson.RootElement.GetProperty("provinceName").GetString());
        Assert.Contains(countiesJson.RootElement.GetProperty("items").EnumerateArray(), county =>
            county.GetProperty("name").GetString() == "اراک");

        using var malformedCode = await client.GetAsync("/api/v2/locations/provinces/abc/counties");
        Assert.Equal(HttpStatusCode.BadRequest, malformedCode.StatusCode);
        using var unknownProvince = await client.GetAsync("/api/v2/locations/provinces/99/counties");
        Assert.Equal(HttpStatusCode.NotFound, unknownProvince.StatusCode);
    }
}
