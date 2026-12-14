using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.WebApi;

namespace WaterMeterServer.WebApi.Tests;

public sealed class ApiRouteRegistrationTests
{
    [Fact]
    public async Task V2_operating_unit_summary_is_mapped_and_county_catalog_is_not_exposed()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<WaterMeterDbContext>(_ => null!);
        await using var app = builder.Build();
        app.MapOperatingUnitEndpoints();
        app.MapLocationEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .ToArray();

        Assert.Contains("/api/v2/operating-units/summary", routes);
        Assert.Contains("/api/v2/locations/provinces", routes);
        Assert.Contains("/api/v2/locations/provinces/{provinceCode}/cities", routes);
        Assert.DoesNotContain("/api/v2/locations/provinces/{provinceCode}/counties", routes);
    }

    [Fact]
    public void V2_location_validation_accepts_only_a_city_from_its_selected_province()
    {
        Assert.True(LocationEndpoints.TryNormalizeLocation("مرکزی", "اراک",
            out var province, out var city, out var error));
        Assert.Equal("مرکزی", province);
        Assert.Equal("اراک", city);
        Assert.Null(error);

        Assert.False(LocationEndpoints.TryNormalizeLocation("مرکزی", "تهران",
            out _, out _, out error));
        Assert.NotNull(error);
        Assert.False(LocationEndpoints.TryNormalizeLocation("نامعتبر", null,
            out _, out _, out error));
        Assert.NotNull(error);
    }
}
