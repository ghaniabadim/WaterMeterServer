using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Services;

public sealed class ApiAccessResolver(WaterMeterDbContext db) : IApiAccessResolver
{
    public async Task<ApiAccessScope?> ResolveAsync(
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
