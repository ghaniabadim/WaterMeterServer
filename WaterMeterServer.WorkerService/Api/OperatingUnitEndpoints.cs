using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class OperatingUnitEndpoints
{
    public static IEndpointRouteBuilder MapOperatingUnitEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapGet("/operating-units", async (
                HttpContext http, WaterMeterDbContext db, long? parentId, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                var query = ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope);
                if (parentId is long requestedParent)
                {
                    if (!await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                            .AnyAsync(unit => unit.Id == requestedParent, ct))
                        return Results.NotFound();
                    query = query.Where(unit => unit.ParentId == requestedParent);
                }
                else
                {
                    query = query.Where(unit => unit.ParentId == null ||
                        !ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                            .Any(parent => parent.Id == unit.ParentId));
                }

                var units = await query.OrderBy(unit => unit.Name).ToListAsync(ct);
                return Results.Ok(units.Select(ToResponse).ToArray());
            });

            api.MapGet("/operating-units/{id:long}", async (
                HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var item = await ApiAccessContext.WithinScope(
                        db.OperatingUnits.AsNoTracking(), ApiAccessContext.Get(http))
                    .SingleOrDefaultAsync(unit => unit.Id == id, ct);
                var unit = item is null ? null : ToResponse(item);
                return unit is null ? Results.NotFound() : Results.Ok(unit);
            });

            api.MapPost("/operating-units", async (
                HttpContext http, CreateOperatingUnitRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("operating-units.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidate(request.Name, request.OfficeAddress, request.Phone,
                        request.BoundaryGeoJson, out var error))
                    return Results.BadRequest(new { message = error });

                long? tenantId = await ResolveTenantIdAsync(db, scope, request.TenantCode, ct);
                if (tenantId is null)
                    return Results.BadRequest(new { message = "Tenant فعال و یکتا الزامی است." });

                if (request.ParentId is null && !scope.IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (request.ParentId is long parentId &&
                    !await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                        .AnyAsync(unit => unit.Id == parentId && unit.TenantId == tenantId, ct))
                    return Results.NotFound();
                if (!await IsValidContactUserAsync(db, request.ContactUserId, tenantId.Value, ct))
                    return Results.BadRequest(new { message = "رابط باید کاربر فعال همان Tenant باشد." });

                var unit = new OperatingUnit
                {
                    TenantId = tenantId.Value,
                    Name = request.Name!.Trim(),
                    ParentId = request.ParentId,
                    OfficeAddress = NormalizeOptional(request.OfficeAddress),
                    Phone = NormalizeOptional(request.Phone),
                    ContactUserId = request.ContactUserId,
                    BoundaryGeoJson = NormalizeOptional(request.BoundaryGeoJson),
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                db.OperatingUnits.Add(unit);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "operating_unit.create", $"operating_unit:{unit.Id}",
                    new { unit.Id, unit.TenantId, unit.ParentId }, ct);
                return Results.Created($"/api/v1/operating-units/{unit.Id}", ToResponse(unit));
            });

            api.MapPut("/operating-units/{id:long}", async (
                HttpContext http, long id, UpdateOperatingUnitRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("operating-units.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidate(request.Name, request.OfficeAddress, request.Phone,
                        request.BoundaryGeoJson, out var error))
                    return Results.BadRequest(new { message = error });

                var unit = await ApiAccessContext.WithinScope(db.OperatingUnits, scope)
                    .SingleOrDefaultAsync(item => item.Id == id, ct);
                if (unit is null) return Results.NotFound();
                if (request.ParentId == id ||
                    (request.ParentId is long newParentId &&
                     !await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                         .AnyAsync(parent => parent.Id == newParentId && parent.TenantId == unit.TenantId, ct)))
                    return Results.BadRequest(new { message = "واحد والد باید در همان محدوده و Tenant باشد." });
                if (request.ParentId is null && !scope.IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (request.ParentId is long proposedParent &&
                    await WouldCreateCycleAsync(db, id, proposedParent, unit.TenantId, ct))
                    return Results.BadRequest(new { message = "واحد نمی‌تواند والد خودش یا یکی از فرزندانش باشد." });
                if (!await IsValidContactUserAsync(db, request.ContactUserId, unit.TenantId, ct))
                    return Results.BadRequest(new { message = "رابط باید کاربر فعال همان Tenant باشد." });

                unit.Name = request.Name!.Trim();
                unit.ParentId = request.ParentId;
                unit.OfficeAddress = NormalizeOptional(request.OfficeAddress);
                unit.Phone = NormalizeOptional(request.Phone);
                unit.ContactUserId = request.ContactUserId;
                unit.BoundaryGeoJson = NormalizeOptional(request.BoundaryGeoJson);
                unit.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "operating_unit.update", $"operating_unit:{id}",
                    new { unit.Id, unit.TenantId, unit.ParentId }, ct);
                return Results.Ok(ToResponse(unit));
            });

            api.MapDelete("/operating-units/{id:long}", async (
                HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("operating-units.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var unit = await ApiAccessContext.WithinScope(db.OperatingUnits, scope)
                    .SingleOrDefaultAsync(item => item.Id == id, ct);
                if (unit is null) return Results.NotFound();
                bool hasActiveChildren = await db.OperatingUnits.AnyAsync(
                    child => child.ParentId == id && !child.IsArchived, ct);
                bool hasLinkedData = await db.Devices.AnyAsync(device => device.OperatingUnitId == id, ct) ||
                    await db.Subscriptions.AnyAsync(subscription => subscription.OperatingUnitId == id, ct) ||
                    await db.Subscribers.AnyAsync(subscriber => subscriber.OperatingUnitId == id, ct);
                if (hasActiveChildren || hasLinkedData)
                    return Results.Conflict(new { message = "ابتدا کنتورها، مشترکین، اشتراک‌ها یا واحدهای فرزند را منتقل کنید." });

                unit.IsArchived = true;
                unit.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "operating_unit.archive", $"operating_unit:{id}", new { unit.Id }, ct);
                return Results.NoContent();
            });
        }
        return endpoints;
    }

    private static async Task<long?> ResolveTenantIdAsync(
        WaterMeterDbContext db, ApiAccessScope scope, string? tenantCode, CancellationToken ct)
    {
        if (scope.TenantId is long scopedTenantId)
            return scopedTenantId;
        if (!scope.IsSystemAdministrator || string.IsNullOrWhiteSpace(tenantCode))
            return null;
        var ids = await db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Code == tenantCode.Trim() && tenant.Status == TenantStatus.Active)
            .Select(tenant => tenant.Id).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    private static async Task<bool> IsValidContactUserAsync(
        WaterMeterDbContext db, long? userId, long tenantId, CancellationToken ct) =>
        userId is null || await db.ApiUsers.AsNoTracking().AnyAsync(
            user => user.Id == userId && user.TenantId == tenantId && user.IsActive, ct);

    private static async Task<bool> WouldCreateCycleAsync(
        WaterMeterDbContext db, long unitId, long parentId, long tenantId, CancellationToken ct)
    {
        var parents = await db.OperatingUnits.AsNoTracking()
            .Where(unit => unit.TenantId == tenantId && !unit.IsArchived)
            .Select(unit => new { unit.Id, unit.ParentId })
            .ToDictionaryAsync(unit => unit.Id, unit => unit.ParentId, ct);
        var visited = new HashSet<long>();
        long? current = parentId;
        while (current is long currentId && visited.Add(currentId))
        {
            if (currentId == unitId) return true;
            current = parents.GetValueOrDefault(currentId);
        }
        return current is not null;
    }

    private static bool TryValidate(
        string? name, string? address, string? phone, string? boundaryGeoJson, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 160 ||
            address?.Length > 512 || phone?.Length > 32)
        {
            error = "نام واحد الزامی و حداکثر ۱۶۰ نویسه است؛ آدرس حداکثر ۵۱۲ و تلفن حداکثر ۳۲ نویسه باشد.";
            return false;
        }
        return GeoJsonPolygon.TryValidate(boundaryGeoJson, out error);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static OperatingUnitResponse ToResponse(OperatingUnit unit) => new(
        unit.Id, unit.TenantId, unit.Name, unit.ParentId, unit.OfficeAddress, unit.Phone,
        unit.ContactUserId, unit.BoundaryGeoJson, unit.CreatedAt, unit.UpdatedAt);

    public sealed record CreateOperatingUnitRequest(
        string? Name, long? ParentId, string? TenantCode, string? OfficeAddress,
        string? Phone, long? ContactUserId, string? BoundaryGeoJson);
    public sealed record UpdateOperatingUnitRequest(
        string? Name, long? ParentId, string? OfficeAddress,
        string? Phone, long? ContactUserId, string? BoundaryGeoJson);
    public sealed record OperatingUnitResponse(
        long Id, long TenantId, string Name, long? ParentId, string? OfficeAddress,
        string? Phone, long? ContactUserId, string? BoundaryGeoJson, DateTime CreatedAt, DateTime UpdatedAt);

    private static class GeoJsonPolygon
    {
        public static bool TryValidate(string? value, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(value)) return true;
            if (value.Length > 131_072)
            {
                error = "محدودهٔ جغرافیایی حداکثر ۱۲۸ کیلوبایت باشد.";
                return false;
            }
            try
            {
                using var document = JsonDocument.Parse(value);
                var root = document.RootElement;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "Polygon" ||
                    !root.TryGetProperty("coordinates", out var rings) ||
                    rings.ValueKind != JsonValueKind.Array || rings.GetArrayLength() == 0)
                    return Invalid(out error);

                foreach (var ring in rings.EnumerateArray())
                {
                    if (ring.ValueKind != JsonValueKind.Array || ring.GetArrayLength() < 4)
                        return Invalid(out error);
                    var points = new List<(double Longitude, double Latitude)>();
                    foreach (var point in ring.EnumerateArray())
                    {
                        if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2)
                            return Invalid(out error);
                        var coordinates = point.EnumerateArray().ToArray();
                        if (!coordinates[0].TryGetDouble(out var longitude) ||
                            !coordinates[1].TryGetDouble(out var latitude) ||
                            longitude is < -180 or > 180 || latitude is < -90 or > 90)
                            return Invalid(out error);
                        points.Add((longitude, latitude));
                    }
                    if (points[0] != points[^1]) return Invalid(out error);
                }
                return true;
            }
            catch (JsonException)
            {
                return Invalid(out error);
            }

            static bool Invalid(out string? validationError)
            {
                validationError = "محدوده باید GeoJSON از نوع Polygon با حلقه‌های بسته و مختصات معتبر باشد.";
                return false;
            }
        }
    }
}
