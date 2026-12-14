using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using WaterMeterServer.Application.Abstractions;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.WebApi;

public static class AuditEventEndpoints
{
    public static IEndpointRouteBuilder MapAuditEventEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {
            api.MapGet("/audit/events", async (
                HttpContext http,
                IApiAuditEventQuery auditEvents,
                ISystemEventLogger logger,
                int? limit,
                long? beforeId,
                CancellationToken cancellationToken) =>
            {
                ApiAccessScope scope = ApiAccessContext.Get(http);
                if (!scope.IsSystemAdministrator || !scope.HasPermission("audit.read"))
                {
                    await ApiAccessContext.AuditRestrictedReadDeniedAsync(http, logger, scope);
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                int pageSize = limit ?? 50;
                if (pageSize is < 1 or > 100 || beforeId is <= 0)
                    return Results.BadRequest(new { message = "limit must be 1-100 and beforeId must be positive." });

                var events = (await auditEvents.ListAsync(pageSize, beforeId, cancellationToken))
                    .Select(entry => new AuditEventResponse(entry.Id, entry.Level.ToString(),
                        entry.Message, entry.Timestamp))
                    .ToArray();

                return Results.Ok(events);
            });
        }

        return endpoints;
    }

    private sealed record AuditEventResponse(long Id, string Level, string Message, DateTime Timestamp);
}
