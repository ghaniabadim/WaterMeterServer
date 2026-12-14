using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WebApi;

public static class OperatingUnitEndpoints
{
    public static IEndpointRouteBuilder MapOperatingUnitEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {
            api.MapGet("/operating-units/summary", async (HttpContext http, WaterMeterDbContext db,
                IConfiguration configuration, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                int? configuredThreshold = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (configuredThreshold is null)
                    return Results.Problem(
                        title: "تنظیم آستانهٔ اتصال پیکربندی نشده است.",
                        detail: "تنظیم Dashboard:RecentlySeenWithinMinutes باید در تنظیمات سرور مقداردهی شود.",
                        statusCode: StatusCodes.Status500InternalServerError);
                int threshold = configuredThreshold.Value;
                if (threshold is < 1 or > 10080)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید ۱ تا ۱۰۰۸۰ باشد." });

                var units = ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking()
                    .Where(unit => !unit.IsArchived && unit.Tenant.Status == TenantStatus.Active), scope);
                var meters = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope);
                int unitCount = await units.CountAsync(ct);
                var cutoff = SystemClock.Instance.GetCurrentInstant() - Duration.FromMinutes(threshold);
                var meterCounts = await meters.GroupBy(_ => 1)
                    .Select(group => new
                    {
                        Total = group.Count(),
                        RecentlySeen = group.Count(device => device.LastSeenAt != null && device.LastSeenAt >= cutoff)
                    })
                    .SingleOrDefaultAsync(ct);

                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(new OperatingUnitSummaryResponse(unitCount,
                    meterCounts?.Total ?? 0, meterCounts?.RecentlySeen ?? 0, threshold));
            });

            api.MapGet("/operating-units", async (
                HttpContext http, WaterMeterDbContext db, IConfiguration configuration,
                long? parentId, string? search, string? province, string? city, string? contactName,
                int? minimumChildCount, int? maximumChildCount, int? minimumMeterCount, int? maximumMeterCount,
                string? sortBy, string? sortOrder, bool? archived, string? archiveState,
                int? limit, int? offset, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                bool versionTwo = http.Request.Path.Value?.StartsWith(
                    "/api/v2/", StringComparison.OrdinalIgnoreCase) == true;
                int take = limit ?? 100;
                int skip = offset ?? 0;
                string archiveFilter = string.IsNullOrWhiteSpace(archiveState)
                    ? archived == true ? "archived" : "active"
                    : archiveState.Trim().ToLowerInvariant();
                bool includeArchived = archiveFilter is "archived" or "all";
                if (archiveFilter is not ("active" or "archived" or "all") ||
                    minimumChildCount is < 0 || maximumChildCount is < 0 ||
                    minimumMeterCount is < 0 || maximumMeterCount is < 0 ||
                    minimumChildCount is int minChildren && maximumChildCount is int maxChildren && minChildren > maxChildren ||
                    minimumMeterCount is int minMeters && maximumMeterCount is int maxMeters && minMeters > maxMeters)
                    return Results.BadRequest(new { message = "فیلتر آرشیو یا بازهٔ شمار زیرمجموعه/کنتور نامعتبر است." });
                if (includeArchived && !scope.IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (search?.Length > 200 || province?.Length > 100 || city?.Length > 100 || contactName?.Length > 100 ||
                    !string.IsNullOrWhiteSpace(province) && !LocationEndpoints.IsKnownProvince(province) ||
                    !string.IsNullOrWhiteSpace(city) && !LocationEndpoints.TryResolveCityNames([city], out _) ||
                    !string.IsNullOrWhiteSpace(province) && !string.IsNullOrWhiteSpace(city) &&
                        !LocationEndpoints.TryNormalizeLocation(province, city, out _, out _, out _) ||
                    (versionTwo && (take is < 1 or > 200 || skip < 0)) ||
                    sortBy is not null && !new[] { "name", "metercount", "totalmeters", "children", "childcount", "recentlyseen", "createdat" }
                        .Contains(sortBy.Trim(), StringComparer.OrdinalIgnoreCase) ||
                    sortOrder is not null && !new[] { "asc", "desc" }
                        .Contains(sortOrder.Trim(), StringComparer.OrdinalIgnoreCase))
                    return Results.BadRequest(new { message = "فیلتر یا مرتب‌سازی واحد بهره‌برداری نامعتبر است." });
                var allUnitsQuery = db.OperatingUnits.AsNoTracking()
                    .Where(unit => unit.Tenant.Status == TenantStatus.Active);
                var baseQuery = archiveFilter switch
                {
                    "archived" => allUnitsQuery.Where(unit => unit.IsArchived),
                    "all" when scope.IsSystemAdministrator => allUnitsQuery,
                    _ => ApiAccessContext.WithinScope(allUnitsQuery.Where(unit => !unit.IsArchived), scope)
                };
                var query = baseQuery;
                int? configuredRecentMinutes = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (configuredRecentMinutes is null)
                    return Results.Problem(title: "تنظیم آستانهٔ اتصال پیکربندی نشده است.",
                        detail: "تنظیم Dashboard:RecentlySeenWithinMinutes باید در تنظیمات سرور مقداردهی شود.",
                        statusCode: StatusCodes.Status500InternalServerError);
                int effectiveRecentMinutes = configuredRecentMinutes.Value;
                if (effectiveRecentMinutes is < 1 or > 10080)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید ۱ تا ۱۰۰۸۰ باشد." });
                if (!string.IsNullOrWhiteSpace(search))
                {
                    string term = search.Trim().ToLowerInvariant();
                    query = query.Where(unit => unit.Name.ToLower().Contains(term) ||
                        (unit.OfficeAddress != null && unit.OfficeAddress.ToLower().Contains(term)) ||
                        (unit.Phone != null && unit.Phone.Contains(term)) ||
                        (unit.ContactUser != null && unit.ContactUser.FullName != null &&
                            unit.ContactUser.FullName.ToLower().Contains(term)) ||
                        (unit.ContactUser != null && unit.ContactUser.MobilePhone != null &&
                            unit.ContactUser.MobilePhone.Contains(term)));
                }
                if (!string.IsNullOrWhiteSpace(province))
                {
                    string value = province.Trim().ToLowerInvariant();
                    query = query.Where(unit => unit.Province != null && unit.Province.ToLower() == value);
                }
                if (!string.IsNullOrWhiteSpace(city))
                {
                    string value = city.Trim().ToLowerInvariant();
                    query = query.Where(unit => unit.City != null && unit.City.ToLower() == value);
                }
                if (!string.IsNullOrWhiteSpace(contactName))
                {
                    string value = contactName.Trim();
                    query = query.Where(unit => unit.ContactUser != null &&
                        unit.ContactUser.FullName != null && EF.Functions.ILike(unit.ContactUser.FullName, $"%{value}%"));
                }
                if (minimumChildCount is int childMinimum)
                    query = query.Where(unit => db.OperatingUnits.Count(child => child.ParentId == unit.Id && !child.IsArchived) >= childMinimum);
                if (maximumChildCount is int childMaximum)
                    query = query.Where(unit => db.OperatingUnits.Count(child => child.ParentId == unit.Id && !child.IsArchived) <= childMaximum);
                if (minimumMeterCount is int meterMinimum)
                    query = query.Where(unit => db.Devices.Count(device => device.OperatingUnitId == unit.Id && !device.IsArchived) >= meterMinimum);
                if (maximumMeterCount is int meterMaximum)
                    query = query.Where(unit => db.Devices.Count(device => device.OperatingUnitId == unit.Id && !device.IsArchived) <= meterMaximum);
                if (parentId is long requestedParent)
                {
                    if (!await baseQuery.AnyAsync(unit => unit.Id == requestedParent, ct))
                        return Results.NotFound();
                    query = query.Where(unit => unit.ParentId == requestedParent);
                }
                else if (archiveFilter != "archived")
                {
                    var visibleParents = baseQuery;
                    query = query.Where(unit => unit.ParentId == null ||
                        !visibleParents.Any(parent => parent.Id == unit.ParentId));
                }

                int total = await query.CountAsync(ct);
                var cutoff = SystemClock.Instance.GetCurrentInstant() - Duration.FromMinutes(effectiveRecentMinutes);
                bool descending = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);
                var orderedQuery = query;
                switch (sortBy?.Trim().ToLowerInvariant())
                {
                    case "metercount":
                    case "totalmeters":
                        orderedQuery = descending
                            ? query.OrderByDescending(unit => db.Devices.AsNoTracking().Count(device =>
                                !device.IsArchived && device.OperatingUnitId == unit.Id)).ThenBy(unit => unit.Name).ThenBy(unit => unit.Id)
                            : query.OrderBy(unit => db.Devices.AsNoTracking().Count(device =>
                                !device.IsArchived && device.OperatingUnitId == unit.Id)).ThenBy(unit => unit.Name).ThenBy(unit => unit.Id);
                        break;
                    case "children":
                    case "childcount":
                        orderedQuery = descending
                            ? query.OrderByDescending(unit => db.OperatingUnits.Count(child => child.ParentId == unit.Id && !child.IsArchived)).ThenBy(unit => unit.Name).ThenBy(unit => unit.Id)
                            : query.OrderBy(unit => db.OperatingUnits.Count(child => child.ParentId == unit.Id && !child.IsArchived)).ThenBy(unit => unit.Name).ThenBy(unit => unit.Id);
                        break;
                    case "recentlyseen":
                        orderedQuery = descending
                            ? query.OrderByDescending(unit => db.Devices.AsNoTracking().Count(device =>
                                !device.IsArchived && device.OperatingUnitId == unit.Id && device.LastSeenAt >= cutoff))
                                .ThenBy(unit => unit.Name).ThenBy(unit => unit.Id)
                            : query.OrderBy(unit => db.Devices.AsNoTracking().Count(device =>
                                !device.IsArchived && device.OperatingUnitId == unit.Id && device.LastSeenAt >= cutoff))
                                .ThenBy(unit => unit.Name).ThenBy(unit => unit.Id);
                        break;
                    case "createdat":
                        orderedQuery = descending
                            ? query.OrderByDescending(unit => unit.CreatedAt).ThenBy(unit => unit.Id)
                            : query.OrderBy(unit => unit.CreatedAt).ThenBy(unit => unit.Id);
                        break;
                    default:
                        orderedQuery = descending
                            ? query.OrderByDescending(unit => unit.Name).ThenBy(unit => unit.Id)
                            : query.OrderBy(unit => unit.Name).ThenBy(unit => unit.Id);
                        break;
                }
                var unitsQuery = versionTwo
                    ? orderedQuery.Skip(skip).Take(take)
                    : orderedQuery;
                var units = await unitsQuery.Include(unit => unit.ContactUser).ToListAsync(ct);
                var unitIds = units.Select(unit => unit.Id).ToArray();
                var counts = unitIds.Length == 0
                    ? new Dictionary<long, (int Total, int RecentlySeen)>()
                    : await db.Devices.AsNoTracking().Where(device => !device.IsArchived && device.OperatingUnitId.HasValue &&
                            unitIds.Contains(device.OperatingUnitId.Value))
                        .GroupBy(device => device.OperatingUnitId!.Value)
                        .Select(group => new { OperatingUnitId = group.Key, Total = group.Count(),
                            RecentlySeen = group.Count(device => device.LastSeenAt >= cutoff) })
                        .ToDictionaryAsync(item => item.OperatingUnitId,
                            item => (item.Total, item.RecentlySeen), ct);
                var childCounts = unitIds.Length == 0
                    ? new Dictionary<long, int>()
                    : await db.OperatingUnits.AsNoTracking().Where(child => !child.IsArchived &&
                            child.ParentId.HasValue && unitIds.Contains(child.ParentId.Value))
                        .GroupBy(child => child.ParentId!.Value)
                        .Select(group => new { ParentId = group.Key, Count = group.Count() })
                        .ToDictionaryAsync(item => item.ParentId, item => item.Count, ct);
                var items = units.Select(unit => ToResponse(unit,
                    counts.GetValueOrDefault(unit.Id).Total,
                    counts.GetValueOrDefault(unit.Id).RecentlySeen, effectiveRecentMinutes,
                    childCounts.GetValueOrDefault(unit.Id))).ToArray();
                if (versionTwo)
                    return Results.Ok(new OperatingUnitPageResponse(items, total, take, skip));
                return Results.Ok(items);
            });

            api.MapGet("/operating-units/{id:long}", async (
                HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var item = await ApiAccessContext.WithinScope(
                        db.OperatingUnits.AsNoTracking(), ApiAccessContext.Get(http))
                    .Include(unit => unit.ContactUser)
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
                if (!TryValidate(request.Name, request.OfficeAddress, request.Phone, request.Province, request.City,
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
                    Province = NormalizeOptional(request.Province),
                    City = NormalizeOptional(request.City),
                    Phone = NormalizeOptional(request.Phone),
                    ContactUserId = request.ContactUserId,
                    BoundaryGeoJson = NormalizeOptional(request.BoundaryGeoJson),
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                db.OperatingUnits.Add(unit);
                await db.SaveChangesAsync(ct);
                await db.Entry(unit).Reference(item => item.ContactUser).LoadAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    http, "operating_unit.create", $"operating_unit:{unit.Id}",
                    new { unit.Id, unit.TenantId, unit.ParentId }, ct);
                return Results.Created(ApiResourceLocation.For(http, $"operating-units/{unit.Id}"),
                    ToResponse(unit));
            });

            api.MapPut("/operating-units/{id:long}", async (
                HttpContext http, long id, UpdateOperatingUnitRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("operating-units.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidate(request.Name, request.OfficeAddress, request.Phone, request.Province, request.City,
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
                unit.Province = NormalizeOptional(request.Province);
                unit.City = NormalizeOptional(request.City);
                unit.Phone = NormalizeOptional(request.Phone);
                unit.ContactUserId = request.ContactUserId;
                unit.BoundaryGeoJson = NormalizeOptional(request.BoundaryGeoJson);
                unit.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await db.Entry(unit).Reference(item => item.ContactUser).LoadAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    http, "operating_unit.update", $"operating_unit:{id}",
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
                    http, "operating_unit.archive", $"operating_unit:{id}", new { unit.Id }, ct);
                return Results.NoContent();
            });

            api.MapPost("/operating-units/{id:long}/restore", async (
                HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.IsSystemAdministrator || !scope.HasPermission("operating-units.manage"))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var unit = await db.OperatingUnits.SingleOrDefaultAsync(item => item.Id == id, ct);
                if (unit is null) return Results.NotFound();
                if (!unit.IsArchived) return Results.Ok(ToResponse(unit));
                if (unit.ParentId is long parentId && await db.OperatingUnits.AnyAsync(
                        parent => parent.Id == parentId && parent.IsArchived, ct))
                    return Results.Conflict(new { message = "ابتدا واحد والد را بازیابی کنید." });
                unit.IsArchived = false;
                unit.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(http, "operating_unit.restore",
                    $"operating_unit:{id}", new { unit.Id, unit.TenantId }, ct);
                return Results.Ok(ToResponse(unit));
            });
        }
        endpoints.MapPatch("/api/v2/operating-units/{id:long}", async (HttpContext http, long id,
            SetArchiveStateRequest request, WaterMeterDbContext db, CancellationToken ct) =>
        {
            if (request.IsArchived is null) return Results.BadRequest(new { message = "فیلد isArchived الزامی است." });
            if (request.IsArchived.Value) return Results.BadRequest(new { message = "برای آرشیو از DELETE استفاده کنید." });
            var scope = ApiAccessContext.Get(http);
            if (!scope.IsSystemAdministrator || !scope.HasPermission("operating-units.manage"))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var unit = await db.OperatingUnits.SingleOrDefaultAsync(item => item.Id == id && item.IsArchived, ct);
            if (unit is null) return Results.NotFound();
            if (unit.ParentId is long parentId && await db.OperatingUnits.AnyAsync(
                    parent => parent.Id == parentId && parent.IsArchived, ct))
                return Results.Conflict(new { message = "ابتدا واحد والد را بازیابی کنید." });
            unit.IsArchived = false;
            unit.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await ApiAccessContext.AuditSensitiveOperationAsync(http, "operating_unit.restore",
                $"operating_unit:{id}", new { unit.Id, unit.TenantId }, ct);
            return Results.Ok(ToResponse(unit));
        });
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
            .OrderBy(tenant => tenant.Id).Select(tenant => tenant.Id).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    private static async Task<bool> IsValidContactUserAsync(
        WaterMeterDbContext db, long? userId, long tenantId, CancellationToken ct) =>
        userId is null || await db.ApiUsers.AsNoTracking().AnyAsync(
            user => user.Id == userId && user.TenantId == tenantId && user.IsActive &&
                !user.IsPendingReview && !user.IsArchived, ct);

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
        string? name, string? address, string? phone, string? province, string? city,
        string? boundaryGeoJson, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 160 ||
            address?.Length > 512 || phone?.Length > 32 || province?.Length > 100 || city?.Length > 100)
        {
            error = "نام واحد الزامی و حداکثر ۱۶۰ نویسه است؛ آدرس حداکثر ۵۱۲ و تلفن حداکثر ۳۲ نویسه باشد.";
            return false;
        }
        if (!LocationEndpoints.TryNormalizeLocation(province, city, out _, out _, out error))
            return false;
        return GeoJsonPolygon.TryValidate(boundaryGeoJson, out error);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static OperatingUnitResponse ToResponse(OperatingUnit unit, int? meterCount = null,
        int? recentlySeenMeterCount = null, int? recentWithinMinutes = null, int? childCount = null) => new(
        unit.Id, unit.TenantId, unit.Name, unit.ParentId, unit.OfficeAddress, unit.Phone,
        unit.Province, unit.City, unit.ContactUserId, unit.ContactUser?.FullName, unit.ContactUser?.MobilePhone,
        unit.BoundaryGeoJson, meterCount, childCount, recentlySeenMeterCount, recentWithinMinutes,
        unit.IsArchived, unit.CreatedAt, unit.UpdatedAt);

    public sealed record CreateOperatingUnitRequest(
        string? Name, long? ParentId, string? TenantCode, string? OfficeAddress,
        string? Phone, long? ContactUserId, string? BoundaryGeoJson,
        string? Province = null, string? City = null);
    public sealed record UpdateOperatingUnitRequest(
        string? Name, long? ParentId, string? OfficeAddress,
        string? Phone, long? ContactUserId, string? BoundaryGeoJson,
        string? Province = null, string? City = null);
    public sealed record SetArchiveStateRequest(bool? IsArchived);
    public sealed record OperatingUnitResponse(
        long Id, long TenantId, string Name, long? ParentId, string? OfficeAddress,
        string? Phone, string? Province, string? City, long? ContactUserId,
        string? ContactUserName, string? ContactUserMobilePhone, string? BoundaryGeoJson,
        int? MeterCount, int? ChildCount, int? RecentlySeenMeterCount, int? RecentWithinMinutes, bool IsArchived,
        DateTime CreatedAt, DateTime UpdatedAt);
    public sealed record OperatingUnitPageResponse(
        IReadOnlyList<OperatingUnitResponse> Items, int Total, int Limit, int Offset);
    public sealed record OperatingUnitSummaryResponse(
        int OperatingUnitCount, int MeterCount, int StableConnectionMeterCount, int RecentWithinMinutes);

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
