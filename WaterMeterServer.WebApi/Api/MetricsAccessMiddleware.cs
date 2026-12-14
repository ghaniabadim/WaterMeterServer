using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using WaterMeterServer.Configuration;

namespace WaterMeterServer.WebApi;

public sealed class MetricsAccessMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ApiBindingOptions _options;

    public MetricsAccessMiddleware(RequestDelegate next, ApiBindingOptions options)
    {
        _next = next;
        _options = options;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/metrics", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        if (!_options.MetricsEnabled)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var authorization = context.Request.Headers.Authorization.ToString();
        var suppliedToken = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorization["Bearer ".Length..].Trim()
            : string.Empty;
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(_options.MetricsBearerToken!));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken));
        if (!CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        await _next(context);
    }
}
