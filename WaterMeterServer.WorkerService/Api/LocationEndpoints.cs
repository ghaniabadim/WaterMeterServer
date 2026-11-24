using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace WorkerService.Api;

public static partial class LocationEndpoints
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

        api.MapGet("/provinces/{provinceCode}/counties", (HttpContext http, string provinceCode) =>
        {
            if (!ProvinceCodePattern().IsMatch(provinceCode))
                return Results.BadRequest(new { message = "کد استان باید دو رقم باشد." });
            var province = Catalog.Provinces.SingleOrDefault(item => item.Code == provinceCode);
            if (province is null) return Results.NotFound();

            SetCacheHeaders(http);
            return Results.Ok(new CountyCatalogResponse(Catalog.Version, province.Code, province.Name,
                province.Counties.Select(county => new CountyResponse(county.Code, county.Name)).ToArray()));
        });

        return endpoints;
    }

    public static bool IsValidProvinceCounty(string? provinceName, string? countyName)
    {
        if (string.IsNullOrWhiteSpace(countyName)) return true;
        if (string.IsNullOrWhiteSpace(provinceName)) return false;
        var province = Catalog.Provinces.SingleOrDefault(item =>
            string.Equals(item.Name, provinceName.Trim(), StringComparison.OrdinalIgnoreCase));
        return province?.Counties.Any(item =>
            string.Equals(item.Name, countyName.Trim(), StringComparison.OrdinalIgnoreCase)) == true;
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
        if (catalog.Provinces.Length != 31 || catalog.Provinces.Sum(province => province.Counties.Length) != 484)
            throw new InvalidOperationException("The embedded location catalog has an unexpected record count.");
        return catalog;
    }

    [GeneratedRegex("^[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProvinceCodePattern();

    private sealed record LocationCatalog(string Version, ProvinceRecord[] Provinces);
    private sealed record ProvinceRecord(string Code, string Name, CountyRecord[] Counties);
    private sealed record CountyRecord(string Code, string Name);
    private sealed record ProvinceResponse(string Code, string Name);
    private sealed record CountyResponse(string Code, string Name);
    private sealed record ProvinceCatalogResponse(string Version, ProvinceResponse[] Items);
    private sealed record CountyCatalogResponse(
        string Version, string ProvinceCode, string ProvinceName, CountyResponse[] Items);
}
