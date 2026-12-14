using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using System.Text.Json;

namespace WaterMeterServer.WebApi;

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
        HttpContext context, string action, string meter,
        object outcome, CancellationToken cancellationToken)
    {
        var scope = Get(context);
        await context.RequestServices.GetRequiredService<IApiAuditWriter>().WriteSensitiveOperationAsync(
            scope,
            action,
            meter,
            outcome,
            context.Connection.RemoteIpAddress?.ToString(),
            context.TraceIdentifier,
            cancellationToken);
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
        HttpContext context, ISystemEventLogger logger, ApiAccessScope scope)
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

    public static IQueryable<Device> WithinScope(IQueryable<Device> devices, ApiAccessScope scope)
    {
        IQueryable<Device> query = devices.Where(device => !device.IsArchived);
        if (!scope.IsSystemAdministrator)
        {
            if (scope.TenantId is not long tenantId)
                return query.Where(_ => false);
            query = query.Where(device => device.TenantId == tenantId &&
                device.Tenant != null && device.Tenant.Status == TenantStatus.Active);
        }

        if (scope.EffectiveOperatingUnitIds is { } activeUnitIds)
            return activeUnitIds.Length == 0
                ? query.Where(_ => false)
                : query.Where(device => device.OperatingUnitId.HasValue &&
                    activeUnitIds.Contains(device.OperatingUnitId.Value));
        if (scope.AllowedOperatingUnitIds is { } allowedUnitIds)
            return allowedUnitIds.Length == 0
                ? query.Where(_ => false)
                : query.Where(device => device.OperatingUnitId.HasValue &&
                    allowedUnitIds.Contains(device.OperatingUnitId.Value));
        return query;
    }

    public static IQueryable<OperatingUnit> WithinScope(
        IQueryable<OperatingUnit> units, ApiAccessScope scope)
    {
        IQueryable<OperatingUnit> query = units.Where(unit => !unit.IsArchived &&
            unit.Tenant.Status == TenantStatus.Active);
        if (scope.TenantId is long tenantId)
            query = query.Where(unit => unit.TenantId == tenantId);
        if (scope.EffectiveOperatingUnitIds is { } activeUnitIds)
            query = activeUnitIds.Length == 0
                ? query.Where(_ => false)
                : query.Where(unit => activeUnitIds.Contains(unit.Id));
        else if (scope.AllowedOperatingUnitIds is { } allowedUnitIds)
            query = allowedUnitIds.Length == 0
                ? query.Where(_ => false)
                : query.Where(unit => allowedUnitIds.Contains(unit.Id));
        return query;
    }

    public static IQueryable<Subscriber> WithinScope(
        IQueryable<Subscriber> subscribers, ApiAccessScope scope)
    {
        IQueryable<Subscriber> query = subscribers;
        if (!scope.IsSystemAdministrator)
        {
            if (scope.TenantId is not long tenantId) return query.Where(_ => false);
            query = query.Where(item => item.TenantId == tenantId &&
                item.Tenant.Status == TenantStatus.Active);
        }
        if (scope.EffectiveOperatingUnitIds is { } activeUnitIds)
            return activeUnitIds.Length == 0 ? query.Where(_ => false) :
                query.Where(item => item.OperatingUnitId.HasValue && activeUnitIds.Contains(item.OperatingUnitId.Value));
        if (scope.AllowedOperatingUnitIds is { } allowedIds)
            return allowedIds.Length == 0 ? query.Where(_ => false) :
                query.Where(item => item.OperatingUnitId.HasValue &&
                    allowedIds.Contains(item.OperatingUnitId.Value));
        return query;
    }

    public static IQueryable<Subscription> WithinScope(
        IQueryable<Subscription> subscriptions, ApiAccessScope scope)
    {
        IQueryable<Subscription> query = subscriptions;
        if (!scope.IsSystemAdministrator)
        {
            if (scope.TenantId is not long tenantId) return query.Where(_ => false);
            query = query.Where(item => item.TenantId == tenantId &&
                item.Tenant.Status == TenantStatus.Active);
        }
        if (scope.EffectiveOperatingUnitIds is { } activeUnitIds)
            return activeUnitIds.Length == 0 ? query.Where(_ => false) :
                query.Where(item => item.OperatingUnitId.HasValue && activeUnitIds.Contains(item.OperatingUnitId.Value));
        if (scope.AllowedOperatingUnitIds is { } allowedIds)
            return allowedIds.Length == 0 ? query.Where(_ => false) :
                query.Where(item => item.OperatingUnitId.HasValue &&
                    allowedIds.Contains(item.OperatingUnitId.Value));
        return query;
    }

    public static bool CanAccessOperatingUnit(ApiAccessScope scope, long operatingUnitId) =>
        (scope.EffectiveOperatingUnitIds is null || scope.EffectiveOperatingUnitIds.Contains(operatingUnitId)) &&
        (scope.AllowedOperatingUnitIds is null || scope.AllowedOperatingUnitIds.Contains(operatingUnitId));

    public static IQueryable<DeviceCommandLog> WithinScope(
        IQueryable<DeviceCommandLog> commands,
        ApiAccessScope scope)
    {
        IQueryable<DeviceCommandLog> query = commands;
        if (!scope.IsSystemAdministrator)
        {
            if (scope.TenantId is not long tenantId)
                return query.Where(_ => false);
            query = query.Where(command => command.Device.TenantId == tenantId &&
                command.Device.Tenant != null && command.Device.Tenant.Status == TenantStatus.Active);
        }

        if (scope.EffectiveOperatingUnitIds is { } activeUnitIds)
            return activeUnitIds.Length == 0 ? query.Where(_ => false) :
                query.Where(command => command.Device.OperatingUnitId.HasValue &&
                    activeUnitIds.Contains(command.Device.OperatingUnitId.Value));
        if (scope.AllowedOperatingUnitIds is { } allowedUnitIds)
            return allowedUnitIds.Length == 0
                ? query.Where(_ => false)
                : query.Where(command => command.Device.OperatingUnitId.HasValue &&
                    allowedUnitIds.Contains(command.Device.OperatingUnitId.Value));
        return query;
    }


}
