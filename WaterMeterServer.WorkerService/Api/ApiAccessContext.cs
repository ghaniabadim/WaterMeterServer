using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Infrastructure.Logging;
using System.Text.Json;

namespace WorkerService.Api;

public static class ApiAccessContext
{
    private const string ItemName = "WaterMeter.ApiAccessScope";

    public static async Task AuditAuthenticationEventAsync(
        HttpContext context,
        SystemEventLogger logger,
        string outcome,
        ApiCredentialScope? scope)
    {
        try
        {
            await logger.LogEventAsync(
                outcome == "succeeded"
                    ? WaterMeterServer.Domain.Entities.LogLevel.Info
                    : WaterMeterServer.Domain.Entities.LogLevel.Warning,
                "ApiAudit",
                JsonSerializer.Serialize(new
                {
                    action = "auth.login",
                    outcome,
                    role = scope?.Role.ToString(),
                    tenantCode = scope?.TenantCode,
                    clientIp = context.Connection.RemoteIpAddress?.ToString(),
                    traceId = context.TraceIdentifier
                }));
        }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("ApiAudit")
                .LogError(exception, "Failed to persist API authentication audit event.");
        }
    }

    public static ApiAccessScope Get(HttpContext context) =>
        context.Items[ItemName] as ApiAccessScope
        ?? throw new InvalidOperationException("The API authorization middleware did not resolve an access scope.");

    public static void Set(HttpContext context, ApiAccessScope scope) => context.Items[ItemName] = scope;

    public static async Task AuditSensitiveOperationAsync(
        WaterMeterDbContext db, HttpContext context, string action, string meter,
        object outcome, CancellationToken cancellationToken)
    {
        var scope = Get(context);
        db.SystemEventLogs.Add(new SystemEventLog
        {
            Level = WaterMeterServer.Domain.Entities.LogLevel.Info,
            Category = "ApiAudit",
            Message = JsonSerializer.Serialize(new
            {
                action,
                meter,
                outcome,
                role = scope.Role.ToString(),
                tenantId = scope.TenantId,
                clientIp = context.Connection.RemoteIpAddress?.ToString(),
                traceId = context.TraceIdentifier
            }),
            Timestamp = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public static async Task AuditSensitiveAuthorizationFailureAsync(
        HttpContext context, SystemEventLogger logger, ApiCredentialScope? credentialScope, string reason)
    {
        try
        {
            await logger.LogEventAsync(
                WaterMeterServer.Domain.Entities.LogLevel.Warning,
                "ApiAudit",
                JsonSerializer.Serialize(new
                {
                    action = $"{context.Request.Method} {context.Request.Path}",
                    outcome = "denied",
                    reason,
                    role = credentialScope?.Role.ToString(),
                    tenantCode = credentialScope?.TenantCode,
                    clientIp = context.Connection.RemoteIpAddress?.ToString(),
                    traceId = context.TraceIdentifier
                }));
        }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("ApiAudit")
                .LogError(exception, "Failed to persist API authorization audit event.");
        }
    }

    public static async Task AuditRestrictedReadDeniedAsync(
        HttpContext context, SystemEventLogger logger, ApiAccessScope scope)
    {
        try
        {
            await logger.LogEventAsync(
                WaterMeterServer.Domain.Entities.LogLevel.Warning,
                "ApiAudit",
                JsonSerializer.Serialize(new
                {
                    action = "audit.events.read",
                    outcome = "denied",
                    reason = "system_administrator_required",
                    role = scope.Role.ToString(),
                    tenantId = scope.TenantId,
                    clientIp = context.Connection.RemoteIpAddress?.ToString(),
                    traceId = context.TraceIdentifier
                }));
        }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("ApiAudit")
                .LogError(exception, "Failed to persist denied audit-read event.");
        }
    }

    public static async Task AuditSensitiveRequestRejectionAsync(HttpContext context, SystemEventLogger logger)
    {
        try
        {
            var scope = context.Items[ItemName] as ApiAccessScope;
            var route = (context.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText;
            await logger.LogEventAsync(
                WaterMeterServer.Domain.Entities.LogLevel.Warning,
                "ApiAudit",
                JsonSerializer.Serialize(new
                {
                    action = $"{context.Request.Method} {route ?? "sensitive_api"}",
                    outcome = "rejected",
                    statusCode = context.Response.StatusCode,
                    role = scope?.Role.ToString(),
                    tenantId = scope?.TenantId,
                    clientIp = context.Connection.RemoteIpAddress?.ToString(),
                    traceId = context.TraceIdentifier
                }));
        }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("ApiAudit")
                .LogError(exception, "Failed to persist API validation audit event.");
        }
    }

    public static async Task<ApiAccessScope?> ResolveAsync(
        WaterMeterDbContext db,
        ApiCredentialScope credentialScope,
        CancellationToken cancellationToken)
    {
        if (credentialScope.Role == ApiRole.SystemAdministrator)
            return new ApiAccessScope(ApiRole.SystemAdministrator, null);

        var tenantIds = await db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Code == credentialScope.TenantCode && tenant.Status == TenantStatus.Active)
            .OrderBy(tenant => tenant.Id)
            .Select(tenant => tenant.Id)
            .Take(2)
            .ToListAsync(cancellationToken);

        // A duplicate code is an invalid identity mapping; fail closed instead of combining tenant data.
        return tenantIds.Count == 1
            ? new ApiAccessScope(credentialScope.Role, tenantIds[0])
            : null;
    }

    public static IQueryable<Device> WithinScope(IQueryable<Device> devices, ApiAccessScope scope)
    {
        if (scope.IsSystemAdministrator)
            return devices;
        if (scope.TenantId is not long tenantId)
            return devices.Where(_ => false);

        return devices.Where(device => device.TenantId == tenantId &&
            device.Tenant != null && device.Tenant.Status == TenantStatus.Active);
    }

    public static IQueryable<DeviceCommandLog> WithinScope(
        IQueryable<DeviceCommandLog> commands,
        ApiAccessScope scope)
    {
        if (scope.IsSystemAdministrator)
            return commands;
        if (scope.TenantId is not long tenantId)
            return commands.Where(_ => false);

        return commands.Where(command => command.Device.TenantId == tenantId &&
            command.Device.Tenant != null && command.Device.Tenant.Status == TenantStatus.Active);
    }
}
