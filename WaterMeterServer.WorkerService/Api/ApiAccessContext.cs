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
        CancellationToken cancellationToken,
        long? activeOperatingUnitId = null,
        string? requestedTenantCode = null)
    {
        if (credentialScope.Role == ApiRole.SystemAdministrator)
        {
            if (activeOperatingUnitId is not long adminUnitId)
                return new ApiAccessScope(ApiRole.SystemAdministrator, null, credentialScope.UserId,
                    RoleCode: credentialScope.RoleCode, Permissions: credentialScope.Permissions);
            var adminUnit = await db.OperatingUnits.AsNoTracking()
                .Where(unit => unit.Id == adminUnitId && !unit.IsArchived &&
                    unit.Tenant.Status == TenantStatus.Active)
                .Select(unit => new { unit.Id, unit.TenantId })
                .SingleOrDefaultAsync(cancellationToken);
            if (adminUnit is null) return null;
            var adminUnits = await db.OperatingUnits.AsNoTracking()
                .Where(unit => unit.TenantId == adminUnit.TenantId && !unit.IsArchived)
                .Select(unit => new { unit.Id, unit.ParentId })
                .ToListAsync(cancellationToken);
            var adminUnitScope = ExpandOperatingUnitScope(adminUnitId, adminUnits.Select(unit =>
                (unit.Id, unit.ParentId)));
            return new ApiAccessScope(ApiRole.SystemAdministrator, adminUnit.TenantId,
                credentialScope.UserId, null, adminUnit.Id, credentialScope.RoleCode,
                credentialScope.Permissions, adminUnitScope);
        }

        var tenants = await db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Status == TenantStatus.Active)
            .Select(tenant => new { tenant.Id, tenant.Code, tenant.ParentId })
            .ToListAsync(cancellationToken);
        var selectedCode = string.IsNullOrWhiteSpace(requestedTenantCode)
            ? credentialScope.TenantCode
            : requestedTenantCode.Trim();
        var selectedTenants = tenants.Where(tenant => tenant.Code == selectedCode).Take(2).ToArray();
        if (selectedTenants.Length != 1) return null;
        var tenantId = selectedTenants[0].Id;
        var accessibleTenantIds = new HashSet<long> { tenantId };
        if (credentialScope.UserId is null &&
            !string.Equals(selectedCode, credentialScope.TenantCode, StringComparison.Ordinal)) return null;
        if (credentialScope.UserId is long scopedUserId)
        {
            var memberships = await db.ApiUserTenants.AsNoTracking()
                .Where(item => item.ApiUserId == scopedUserId)
                .Select(item => item.TenantId).ToListAsync(cancellationToken);
            // Legacy/bootstrap identities without a membership row continue to use their original tenant.
            if (memberships.Count == 0 && credentialScope.TenantCode is not null)
                memberships = tenants.Where(tenant => tenant.Code == credentialScope.TenantCode)
                    .Select(tenant => tenant.Id).ToList();
            accessibleTenantIds = memberships.ToHashSet();
            bool changed;
            do
            {
                changed = false;
                foreach (var tenant in tenants)
                    if (tenant.ParentId is long parentId && accessibleTenantIds.Contains(parentId) &&
                        accessibleTenantIds.Add(tenant.Id)) changed = true;
            } while (changed);
            if (!accessibleTenantIds.Contains(tenantId)) return null;
        }
        long[]? allowedOperatingUnitIds = null;
        List<(long Id, long? ParentId)>? availableOperatingUnits = null;
        if (credentialScope.UserId is long userId)
        {
            var units = await db.OperatingUnits.AsNoTracking()
                .Where(unit => accessibleTenantIds.Contains(unit.TenantId) && !unit.IsArchived)
                .Select(unit => new { unit.Id, unit.ParentId })
                .ToListAsync(cancellationToken);
            availableOperatingUnits = units.Select(unit => (unit.Id, unit.ParentId)).ToList();
            var allIds = units.Select(unit => unit.Id).ToHashSet();
            var accessible = await db.ApiUserOperatingUnits.AsNoTracking()
                .Where(assignment => assignment.ApiUserId == userId &&
                    accessibleTenantIds.Contains(assignment.OperatingUnit.TenantId) &&
                    !assignment.OperatingUnit.IsArchived)
                .Select(assignment => assignment.OperatingUnitId)
                .ToListAsync(cancellationToken);
            var allowed = accessible.Where(allIds.Contains).ToHashSet();
            var expanded = true;
            while (expanded)
            {
                expanded = false;
                foreach (var unit in units)
                {
                    if (unit.ParentId is long parentId && allowed.Contains(parentId) && allowed.Add(unit.Id))
                        expanded = true;
                }
            }
            allowedOperatingUnitIds = allowed.ToArray();
        }

        if (activeOperatingUnitId is long selectedUnitId)
        {
            bool belongsToTenant = await db.OperatingUnits.AsNoTracking().AnyAsync(
                unit => unit.Id == selectedUnitId && unit.TenantId == tenantId && !unit.IsArchived,
                cancellationToken);
            if (!belongsToTenant || (allowedOperatingUnitIds is not null &&
                !allowedOperatingUnitIds.Contains(selectedUnitId)))
                return null;
        }

        long[]? activeOperatingUnitIds = null;
        if (activeOperatingUnitId is long activeUnitId && availableOperatingUnits is not null)
            activeOperatingUnitIds = ExpandOperatingUnitScope(activeUnitId, availableOperatingUnits,
                allowedOperatingUnitIds?.ToHashSet());
        else if (activeOperatingUnitId is long selectedAdminUnitId && allowedOperatingUnitIds is null)
        {
            var activeUnits = await db.OperatingUnits.AsNoTracking()
                .Where(unit => unit.TenantId == tenantId && !unit.IsArchived)
                .Select(unit => new { unit.Id, unit.ParentId })
                .ToListAsync(cancellationToken);
            activeOperatingUnitIds = ExpandOperatingUnitScope(selectedAdminUnitId,
                activeUnits.Select(unit => (unit.Id, unit.ParentId)));
        }

        return new ApiAccessScope(credentialScope.Role, tenantId, credentialScope.UserId,
            allowedOperatingUnitIds, activeOperatingUnitId, credentialScope.RoleCode, credentialScope.Permissions,
            activeOperatingUnitIds);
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

    private static long[] ExpandOperatingUnitScope(
        long rootId,
        IEnumerable<(long Id, long? ParentId)> units,
        HashSet<long>? permittedIds = null)
    {
        var eligible = units.Where(unit => permittedIds is null || permittedIds.Contains(unit.Id)).ToArray();
        var selected = new HashSet<long>();
        if (eligible.Any(unit => unit.Id == rootId)) selected.Add(rootId);
        bool changed;
        do
        {
            changed = false;
            foreach (var unit in eligible)
                if (unit.ParentId is long parentId && selected.Contains(parentId) && selected.Add(unit.Id))
                    changed = true;
        } while (changed);
        return selected.Order().ToArray();
    }
}
