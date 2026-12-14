using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Routing;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WebApi;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/healthz", () => Results.Ok(new { status = "healthy" }));
        endpoints.MapGet("/readyz", async (WaterMeterDbContext db, HttpContext request) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if (await db.Database.CanConnectAsync(timeout.Token))
                    return Results.Ok(new { status = "ready", dependency = "database" });
            }
            catch (Exception) when (!request.RequestAborted.IsCancellationRequested)
            {
                // Do not expose connection details or credentials in the health response.
            }

            return Results.Json(
                new { status = "not_ready", dependency = "database" },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        });
        return endpoints;
    }
}
