using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class ApiAccessContext
{
    private const string ItemName = "WaterMeter.ApiAccessScope";

    public static ApiAccessScope Get(HttpContext context) =>
        context.Items[ItemName] as ApiAccessScope
        ?? throw new InvalidOperationException("The API authorization middleware did not resolve an access scope.");

    public static void Set(HttpContext context, ApiAccessScope scope) => context.Items[ItemName] = scope;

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
