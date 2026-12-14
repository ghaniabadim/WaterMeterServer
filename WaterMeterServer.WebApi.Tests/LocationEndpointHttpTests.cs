using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using WaterMeterServer.WebApi;

namespace WaterMeterServer.WebApi.Tests;

public sealed class LocationEndpointHttpTests
{
    [Fact]
    public async Task V2_city_catalog_is_public_cached_and_rejects_unknown_province()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseRouting();
        app.UseMiddleware<ApiAuthenticationMiddleware>();
        app.MapLocationEndpoints();
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses;
        using var client = new HttpClient { BaseAddress = new Uri(addresses.Single()) };

        using var provinces = await client.GetAsync("/api/v2/locations/provinces");
        Assert.Equal(HttpStatusCode.OK, provinces.StatusCode);
        using var provinceJson = JsonDocument.Parse(await provinces.Content.ReadAsStringAsync());
        Assert.Equal(31, provinceJson.RootElement.GetProperty("items").GetArrayLength());

        using var response = await client.GetAsync("/api/v2/locations/provinces/23/cities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.Public);
        Assert.Equal(TimeSpan.FromDays(1), response.Headers.CacheControl?.MaxAge);
        Assert.Equal("1404", response.Headers.GetValues("X-Location-Catalog-Version").Single());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("تهران", json.RootElement.GetProperty("provinceName").GetString());
        Assert.Equal(55, json.RootElement.GetProperty("items").GetArrayLength());

        using var missingProvince = await client.GetAsync("/api/v2/locations/provinces/99/cities");
        Assert.Equal(HttpStatusCode.NotFound, missingProvince.StatusCode);

        await app.StopAsync();
    }
}
