using System.Net;
using System.Text.Json;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class LocationCatalogApiTests
{
    [Fact]
    public async Task V2_province_catalog_is_public_cached_and_contains_all_provinces()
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

    }

    [Fact]
    public async Task V2_city_catalog_is_public_cached_and_contains_cities_only_for_requested_province()
    {
        string httpBase = Environment.GetEnvironmentVariable("TEST_WORKER_HTTP_BASE_URL")
            ?? throw new InvalidOperationException("TEST_WORKER_HTTP_BASE_URL must identify the isolated test environment.");
        using var client = new HttpClient { BaseAddress = new Uri(httpBase) };

        using var citiesResponse = await client.GetAsync("/api/v2/locations/provinces/23/cities");
        Assert.Equal(HttpStatusCode.OK, citiesResponse.StatusCode);
        Assert.True(citiesResponse.Headers.CacheControl?.Public == true);
        Assert.Equal(TimeSpan.FromDays(1), citiesResponse.Headers.CacheControl?.MaxAge);
        Assert.Equal("1404", citiesResponse.Headers.GetValues("X-Location-Catalog-Version").Single());
        using var citiesJson = JsonDocument.Parse(await citiesResponse.Content.ReadAsStringAsync());
        Assert.Equal("1404", citiesJson.RootElement.GetProperty("version").GetString());
        Assert.Equal("23", citiesJson.RootElement.GetProperty("provinceCode").GetString());
        Assert.Equal("تهران", citiesJson.RootElement.GetProperty("provinceName").GetString());
        Assert.Equal(55, citiesJson.RootElement.GetProperty("items").GetArrayLength());
        Assert.Contains(citiesJson.RootElement.GetProperty("items").EnumerateArray(), city =>
            city.GetProperty("code").GetString() == "1576" && city.GetProperty("name").GetString() == "تهران");

        using var missingProvinceResponse = await client.GetAsync("/api/v2/locations/provinces/99/cities");
        Assert.Equal(HttpStatusCode.NotFound, missingProvinceResponse.StatusCode);
    }
}
