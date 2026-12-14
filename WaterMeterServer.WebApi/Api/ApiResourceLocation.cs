using Microsoft.AspNetCore.Http;

namespace WaterMeterServer.WebApi;

internal static class ApiResourceLocation
{
    public static string For(HttpContext http, string resourcePath)
    {
        var path = http.Request.Path;
        var prefix = path.StartsWithSegments("/api/v2") ? "/api/v2"
            : path.StartsWithSegments("/api/v1") ? "/api/v1"
            : "/api";

        return $"{http.Request.PathBase}{prefix}/{resourcePath.TrimStart('/')}";
    }
}
