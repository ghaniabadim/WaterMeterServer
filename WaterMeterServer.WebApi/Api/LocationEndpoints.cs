using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace WaterMeterServer.WebApi;

public static class LocationEndpoints
{
    private const string CatalogResourceName = "WorkerService.Api.iran-administrative-divisions-1404.json";
    private static readonly LocationCatalog Catalog = LoadCatalog();

    public static IEndpointRouteBuilder MapLocationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/v2/locations").AllowAnonymous();
        api.MapGet("/provinces", (HttpContext http) =>
        {
            SetCacheHeaders(http);
            return Results.Ok(new ProvinceCatalogResponse(Catalog.Version,
                Catalog.Provinces.Select(province => new ProvinceResponse(province.Code, province.Name)).ToArray()));
        });

        api.MapGet("/provinces/{provinceCode}/cities", (HttpContext http, string provinceCode) =>
        {
            var province = Catalog.Provinces.SingleOrDefault(item =>
                string.Equals(item.Code, provinceCode, StringComparison.Ordinal));
            if (province is null) return Results.NotFound();
            SetCacheHeaders(http);
            return Results.Ok(new CityCatalogResponse(Catalog.Version, province.Code, province.Name,
                province.Cities.Select(city => new CityResponse(city.Code, city.Name)).ToArray()));
        });

        return endpoints;
    }

    private static void SetCacheHeaders(HttpContext http)
    {
        http.Response.Headers.CacheControl = "public, max-age=86400";
        http.Response.Headers["X-Location-Catalog-Version"] = Catalog.Version;
    }

    private static LocationCatalog LoadCatalog()
    {
        using var stream = typeof(LocationEndpoints).Assembly.GetManifestResourceStream(CatalogResourceName)
            ?? throw new InvalidOperationException($"Missing embedded location catalog resource: {CatalogResourceName}");
        var catalog = JsonSerializer.Deserialize<LocationCatalog>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("The embedded location catalog is invalid.");
        if (catalog.Provinces.Length != 31 || catalog.Provinces.Any(province => province.Cities is null) ||
            catalog.Provinces.Sum(province => province.Cities.Length) != 1481 ||
            catalog.Provinces.SelectMany(province => province.Cities).Select(city => city.Code)
                .Distinct(StringComparer.Ordinal).Count() != 1481)
            throw new InvalidOperationException("The embedded location catalog has an unexpected record count.");
        return catalog;
    }

    public static bool TryNormalizeLocation(string? province, string? city,
        out string? canonicalProvince, out string? canonicalCity, out string? error)
    {
        canonicalProvince = null;
        canonicalCity = null;
        error = null;
        if (string.IsNullOrWhiteSpace(province) && string.IsNullOrWhiteSpace(city)) return true;
        string? provinceValue = string.IsNullOrWhiteSpace(province) ? null : NormalizeLocationName(province);
        var provinceRecord = provinceValue is null ? null : Catalog.Provinces.SingleOrDefault(item =>
            string.Equals(NormalizeLocationName(item.Name), provinceValue, StringComparison.Ordinal));
        if (provinceRecord is null)
        {
            error = "استان باید از فهرست مرجع استان‌ها انتخاب شود.";
            return false;
        }
        canonicalProvince = provinceRecord.Name;
        if (string.IsNullOrWhiteSpace(city)) return true;
        string cityValue = NormalizeLocationName(city);
        var cityRecord = provinceRecord.Cities.SingleOrDefault(item =>
            string.Equals(NormalizeLocationName(item.Name), cityValue, StringComparison.Ordinal));
        if (cityRecord is null)
        {
            error = "شهر باید از فهرست مرجع شهرهای استان انتخاب‌شده باشد.";
            return false;
        }
        canonicalCity = cityRecord.Name;
        return true;
    }

    public static bool IsKnownProvince(string? province) =>
        !string.IsNullOrWhiteSpace(province) && Catalog.Provinces.Any(item =>
            string.Equals(NormalizeLocationName(item.Name), NormalizeLocationName(province), StringComparison.Ordinal));

    public static bool TryResolveProvinceNames(IEnumerable<string> provinces, out string[] canonicalProvinces)
    {
        canonicalProvinces = [];
        var requested = provinces.Select(NormalizeLocationName).Distinct(StringComparer.Ordinal).ToArray();
        var matches = Catalog.Provinces
            .Where(province => requested.Contains(NormalizeLocationName(province.Name), StringComparer.Ordinal))
            .Select(province => province.Name).ToArray();
        if (matches.Length != requested.Length) return false;
        canonicalProvinces = matches;
        return true;
    }

    public static bool TryResolveCityNames(IEnumerable<string> cities, out string[] canonicalCities)
    {
        canonicalCities = [];
        var requested = cities.Select(NormalizeLocationName).Distinct(StringComparer.Ordinal).ToArray();
        var matches = Catalog.Provinces.SelectMany(province => province.Cities)
            .Where(city => requested.Contains(NormalizeLocationName(city.Name), StringComparer.Ordinal))
            .Select(city => city.Name).Distinct(StringComparer.Ordinal).ToArray();
        if (matches.Length != requested.Length) return false;
        canonicalCities = matches;
        return true;
    }

    private static string NormalizeLocationName(string value) => value.Trim();

    private sealed record LocationCatalog(string Version, string Source, string License, ProvinceRecord[] Provinces);
    private sealed record ProvinceRecord(string Code, string Name, CityRecord[] Cities);
    private sealed record CityRecord(string Code, string Name);
    private sealed record ProvinceResponse(string Code, string Name);
    private sealed record CityResponse(string Code, string Name);
    private sealed record ProvinceCatalogResponse(string Version, ProvinceResponse[] Items);
    private sealed record CityCatalogResponse(string Version, string ProvinceCode, string ProvinceName, CityResponse[] Items);
}
