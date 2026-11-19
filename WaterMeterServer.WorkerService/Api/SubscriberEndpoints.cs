using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class SubscriberEndpoints
{
    public static IEndpointRouteBuilder MapSubscriberEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var (api, isV2) in new[]
        {
            (endpoints.MapGroup("/api"), false),
            (endpoints.MapGroup("/api/v1"), false),
            (endpoints.MapGroup("/api/v2"), true)
        })
        {
            api.MapGet("/subscribers", async (HttpContext http, WaterMeterDbContext db,
                string? search, string? province, string? city, long? operatingUnitId,
                bool? messagingEnabled, bool? archived, int? limit, int? offset, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                int pageSize = limit ?? 100;
                int pageOffset = offset ?? 0;
                if (pageSize is < 1 or > 200 || pageOffset < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });

                var query = ApiAccessContext.WithinScope(db.Subscribers.AsNoTracking(), scope)
                    .Where(subscriber => archived == true ? subscriber.IsArchived : !subscriber.IsArchived);
                if (!string.IsNullOrWhiteSpace(province))
                    query = query.Where(subscriber => subscriber.Province == province.Trim());
                if (!string.IsNullOrWhiteSpace(city))
                    query = query.Where(subscriber => subscriber.City == city.Trim());
                if (operatingUnitId is long requestedUnit)
                {
                    if (!ApiAccessContext.CanAccessOperatingUnit(scope, requestedUnit)) return Results.Forbid();
                    query = query.Where(subscriber => subscriber.OperatingUnitId == requestedUnit);
                }
                if (messagingEnabled is bool requestedMessaging)
                    query = query.Where(subscriber => subscriber.MessagingEnabled == requestedMessaging);
                if (!string.IsNullOrWhiteSpace(search))
                {
                    string term = search.Trim();
                    if (term.Length > 100)
                        return Results.BadRequest(new { message = "search حداکثر ۱۰۰ نویسه باشد." });
                    query = query.Where(subscriber => EF.Functions.ILike(subscriber.Name, $"%{term}%") ||
                        subscriber.NationalId != null && EF.Functions.ILike(subscriber.NationalId, $"%{term}%") ||
                        subscriber.Phone != null && EF.Functions.ILike(subscriber.Phone, $"%{term}%") ||
                        subscriber.LandlinePhone != null && EF.Functions.ILike(subscriber.LandlinePhone, $"%{term}%") ||
                        subscriber.MobilePhone != null && EF.Functions.ILike(subscriber.MobilePhone, $"%{term}%") ||
                        subscriber.Subscriptions.Any(subscription => (archived == true ? subscription.IsArchived : !subscription.IsArchived) &&
                            EF.Functions.ILike(subscription.AccountNumber, $"%{term}%")));
                }
                int total = await query.CountAsync(ct);
                var result = await query.OrderBy(subscriber => subscriber.Name).ThenBy(subscriber => subscriber.Id)
                    .Skip(pageOffset).Take(pageSize)
                    .Select(subscriber => new SubscriberResponse(subscriber.Id, subscriber.Name,
                        subscriber.NationalId, subscriber.Phone, subscriber.LandlinePhone, subscriber.MobilePhone,
                        subscriber.MessagingPlatform, subscriber.MessagingEnabled,
                        subscriber.Province, subscriber.City, subscriber.Address, subscriber.OperatingUnitId,
                        subscriber.Subscriptions.Where(item => archived == true ? item.IsArchived : !item.IsArchived)
                            .OrderBy(item => item.AccountNumber).ThenBy(item => item.Id)
                            .Select(item => new SubscriptionResponse(item.Id, item.AccountNumber,
                                item.IsActive, item.OperatingUnitId)).ToArray()))
                    .ToListAsync(ct);
                http.Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (isV2) return Results.Ok(new ApiPage<SubscriberResponse>(result, total, pageSize, pageOffset));
                return Results.Ok(result);
            });

            api.MapGet("/subscribers/{id:long}", async (HttpContext http, long id,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var subscriber = await ApiAccessContext.WithinScope(db.Subscribers.AsNoTracking(),
                        ApiAccessContext.Get(http))
                    .Where(item => item.Id == id && !item.IsArchived)
                    .Select(item => new SubscriberResponse(item.Id, item.Name, item.NationalId,
                        item.Phone, item.LandlinePhone, item.MobilePhone, item.MessagingPlatform,
                        item.MessagingEnabled, item.Province, item.City, item.Address,
                        item.OperatingUnitId, item.Subscriptions.Where(sub => !sub.IsArchived)
                            .OrderBy(sub => sub.AccountNumber)
                            .Select(sub => new SubscriptionResponse(sub.Id, sub.AccountNumber,
                                sub.IsActive, sub.OperatingUnitId)).ToArray()))
                    .SingleOrDefaultAsync(ct);
                return subscriber is null ? Results.NotFound() : Results.Ok(subscriber);
            });

            api.MapPost("/subscribers", async (HttpContext http, CreateSubscriberRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidate(request.Name, request.NationalId, request.Phone, request.LandlinePhone,
                        request.MobilePhone, request.MessagingPlatform, request.Province,
                        request.City, request.Address, out var error))
                    return Results.BadRequest(new { message = error });
                long? tenantId = await ResolveTenantIdAsync(db, scope, request.TenantCode, ct);
                if (tenantId is null) return Results.BadRequest(new { message = "Tenant فعال و یکتا الزامی است." });
                long? unitId = request.OperatingUnitId ?? scope.ActiveOperatingUnitId;
                if (!await IsValidUnitAsync(db, scope, tenantId.Value, unitId, ct))
                    return Results.BadRequest(new { message = "واحد بهره‌برداری باید فعال و در محدودهٔ دسترسی باشد." });
                string? nationalId = Normalize(request.NationalId);
                if (nationalId is not null && await db.Subscribers.AnyAsync(item =>
                        item.TenantId == tenantId && item.NationalId == nationalId, ct))
                    return Results.Conflict(new { message = "کد ملی در این Tenant قبلاً ثبت شده است." });

                var subscriber = new Subscriber
                {
                    TenantId = tenantId.Value,
                    OperatingUnitId = unitId,
                    Name = request.Name!.Trim(),
                    NationalId = nationalId,
                    Phone = Normalize(request.Phone),
                    LandlinePhone = Normalize(request.LandlinePhone),
                    MobilePhone = Normalize(request.MobilePhone),
                    MessagingPlatform = Normalize(request.MessagingPlatform),
                    MessagingEnabled = request.MessagingEnabled,
                    Province = Normalize(request.Province),
                    City = Normalize(request.City),
                    Address = Normalize(request.Address),
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                if (request.Subscriptions is { Count: > 0 })
                {
                    if (!TryValidateSubscriptions(request.Subscriptions, out error))
                        return Results.BadRequest(new { message = error });
                    subscriber.Subscriptions = request.Subscriptions.Select(item => new Subscription
                    {
                        TenantId = tenantId.Value,
                        OperatingUnitId = item.OperatingUnitId ?? unitId,
                        AccountNumber = item.AccountNumber.Trim(),
                        IsActive = item.IsActive,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    }).ToList();
                    if (subscriber.Subscriptions.Any(item => item.OperatingUnitId != unitId) ||
                        await HasDuplicateAccountsAsync(db, tenantId.Value,
                            subscriber.Subscriptions.Select(item => item.AccountNumber), ct))
                        return Results.BadRequest(new { message = "اشتراک باید در همان واحد باشد و شمارهٔ اشتراک تکراری نباشد." });
                }
                db.Subscribers.Add(subscriber);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscriber.create",
                    $"subscriber:{subscriber.Id}", new { subscriber.Id, subscriber.TenantId, subscriber.OperatingUnitId }, ct);
                return Results.Created(ApiResourceLocation.For(http, $"subscribers/{subscriber.Id}"),
                    ToResponse(subscriber));
            });

            api.MapPut("/subscribers/{id:long}", async (HttpContext http, long id,
                UpdateSubscriberRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidate(request.Name, request.NationalId, request.Phone, request.LandlinePhone,
                        request.MobilePhone, request.MessagingPlatform, request.Province,
                        request.City, request.Address, out var error))
                    return Results.BadRequest(new { message = error });
                var subscriber = await ApiAccessContext.WithinScope(db.Subscribers, scope)
                    .SingleOrDefaultAsync(item => item.Id == id && !item.IsArchived, ct);
                if (subscriber is null) return Results.NotFound();
                // An omitted unit preserves the subscriber's existing assignment. The active
                // unit is a scope filter, not an implicit reassignment during edits.
                long? unitId = request.OperatingUnitId ?? subscriber.OperatingUnitId ?? scope.ActiveOperatingUnitId;
                if (!await IsValidUnitAsync(db, scope, subscriber.TenantId, unitId, ct))
                    return Results.BadRequest(new { message = "واحد بهره‌برداری باید فعال و در محدودهٔ دسترسی باشد." });
                string? nationalId = Normalize(request.NationalId);
                if (nationalId is not null && await db.Subscribers.AnyAsync(item => item.Id != id &&
                        item.TenantId == subscriber.TenantId && item.NationalId == nationalId, ct))
                    return Results.Conflict(new { message = "کد ملی در این Tenant قبلاً ثبت شده است." });
                if (await db.Devices.AnyAsync(device => device.Subscription != null &&
                        device.Subscription.SubscriberId == id && device.OperatingUnitId != unitId, ct))
                    return Results.Conflict(new { message = "ابتدا واحد کنتورهای مرتبط را هماهنگ کنید." });

                subscriber.Name = request.Name!.Trim();
                subscriber.NationalId = nationalId;
                subscriber.Phone = Normalize(request.Phone);
                if (request.LandlinePhone is not null) subscriber.LandlinePhone = Normalize(request.LandlinePhone);
                if (request.MobilePhone is not null) subscriber.MobilePhone = Normalize(request.MobilePhone);
                if (request.MessagingPlatform is not null) subscriber.MessagingPlatform = Normalize(request.MessagingPlatform);
                subscriber.MessagingEnabled = request.MessagingEnabled;
                subscriber.Province = Normalize(request.Province);
                subscriber.City = Normalize(request.City);
                subscriber.Address = Normalize(request.Address);
                subscriber.OperatingUnitId = unitId;
                subscriber.UpdatedAt = DateTime.UtcNow;
                await db.Subscriptions.Where(item => item.SubscriberId == id && !item.IsArchived)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.OperatingUnitId, unitId)
                        .SetProperty(item => item.UpdatedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscriber.update",
                    $"subscriber:{id}", new { subscriber.Id, subscriber.TenantId, subscriber.OperatingUnitId }, ct);
                return Results.Ok(new { subscriber.Id, subscriber.Name, subscriber.NationalId,
                    subscriber.Phone, subscriber.LandlinePhone, subscriber.MobilePhone,
                    subscriber.MessagingPlatform, subscriber.MessagingEnabled, subscriber.Province, subscriber.City,
                    subscriber.Address, subscriber.OperatingUnitId });
            });

            api.MapPost("/subscribers/{id:long}/restore", async (HttpContext http, long id,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var subscriber = await ApiAccessContext.WithinScope(db.Subscribers, scope)
                    .SingleOrDefaultAsync(item => item.Id == id && item.IsArchived, ct);
                if (subscriber is null) return Results.NotFound();
                subscriber.IsArchived = false;
                subscriber.UpdatedAt = DateTime.UtcNow;
                await db.Subscriptions.Where(item => item.SubscriberId == id && item.IsArchived)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.IsArchived, false)
                        .SetProperty(item => item.UpdatedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscriber.restore",
                    $"subscriber:{id}", new { subscriber.Id }, ct);
                return Results.NoContent();
            });

            api.MapDelete("/subscribers/{id:long}", async (HttpContext http, long id,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var subscriber = await ApiAccessContext.WithinScope(db.Subscribers, scope)
                    .SingleOrDefaultAsync(item => item.Id == id && !item.IsArchived, ct);
                if (subscriber is null) return Results.NotFound();
                if (await db.Devices.AnyAsync(device => device.Subscription != null &&
                        device.Subscription.SubscriberId == id, ct))
                    return Results.Conflict(new { message = "مشترک دارای کنتور مرتبط است؛ ابتدا انتساب کنتور را تغییر دهید." });
                subscriber.IsArchived = true;
                subscriber.UpdatedAt = DateTime.UtcNow;
                await db.Subscriptions.Where(item => item.SubscriberId == id && !item.IsArchived)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.IsArchived, true)
                        .SetProperty(item => item.UpdatedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscriber.archive",
                    $"subscriber:{id}", new { subscriber.Id }, ct);
                return Results.NoContent();
            });

            api.MapPost("/subscribers/{id:long}/subscriptions", async (HttpContext http, long id,
                CreateSubscriptionRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateAccount(request.AccountNumber, out var error))
                    return Results.BadRequest(new { message = error });
                var subscriber = await ApiAccessContext.WithinScope(db.Subscribers, scope)
                    .SingleOrDefaultAsync(item => item.Id == id && !item.IsArchived, ct);
                if (subscriber is null) return Results.NotFound();
                long? unitId = request.OperatingUnitId ?? subscriber.OperatingUnitId ?? scope.ActiveOperatingUnitId;
                if (unitId != subscriber.OperatingUnitId ||
                    !await IsValidUnitAsync(db, scope, subscriber.TenantId, unitId, ct))
                    return Results.BadRequest(new { message = "واحد اشتراک باید با واحد مشترک برابر و در محدودهٔ دسترسی باشد." });
                string account = request.AccountNumber!.Trim();
                if (await db.Subscriptions.AnyAsync(item => item.TenantId == subscriber.TenantId &&
                        item.AccountNumber == account, ct))
                    return Results.Conflict(new { message = "شمارهٔ اشتراک در این Tenant قبلاً ثبت شده است." });
                var subscription = new Subscription
                {
                    TenantId = subscriber.TenantId, SubscriberId = subscriber.Id,
                    OperatingUnitId = unitId, AccountNumber = account, IsActive = request.IsActive,
                    CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
                };
                db.Subscriptions.Add(subscription);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscription.create",
                    $"subscription:{subscription.Id}", new { subscription.Id, subscription.SubscriberId }, ct);
                return Results.Created(ApiResourceLocation.For(http,
                        $"subscribers/{id}/subscriptions/{subscription.Id}"),
                    new SubscriptionResponse(subscription.Id, subscription.AccountNumber,
                        subscription.IsActive, subscription.OperatingUnitId));
            });

            api.MapPut("/subscribers/{id:long}/subscriptions/{subscriptionId:long}", async (
                HttpContext http, long id, long subscriptionId, UpdateSubscriptionRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateAccount(request.AccountNumber, out var error))
                    return Results.BadRequest(new { message = error });
                var subscription = await ApiAccessContext.WithinScope(db.Subscriptions, scope)
                    .SingleOrDefaultAsync(item => item.Id == subscriptionId && item.SubscriberId == id &&
                        !item.IsArchived, ct);
                if (subscription is null) return Results.NotFound();
                string account = request.AccountNumber!.Trim();
                if (await db.Subscriptions.AnyAsync(item => item.Id != subscriptionId &&
                        item.TenantId == subscription.TenantId && item.AccountNumber == account, ct))
                    return Results.Conflict(new { message = "شمارهٔ اشتراک در این Tenant قبلاً ثبت شده است." });
                subscription.AccountNumber = account;
                subscription.IsActive = request.IsActive;
                subscription.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscription.update",
                    $"subscription:{subscriptionId}", new { subscription.Id, subscription.SubscriberId }, ct);
                return Results.Ok(new SubscriptionResponse(subscription.Id, subscription.AccountNumber,
                    subscription.IsActive, subscription.OperatingUnitId));
            });

            api.MapDelete("/subscribers/{id:long}/subscriptions/{subscriptionId:long}", async (
                HttpContext http, long id, long subscriptionId, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var subscription = await ApiAccessContext.WithinScope(db.Subscriptions, scope)
                    .SingleOrDefaultAsync(item => item.Id == subscriptionId && item.SubscriberId == id &&
                        !item.IsArchived, ct);
                if (subscription is null) return Results.NotFound();
                if (await db.Devices.AnyAsync(device => device.SubscriptionId == subscriptionId, ct))
                    return Results.Conflict(new { message = "اشتراک دارای کنتور مرتبط است؛ ابتدا انتساب کنتور را تغییر دهید." });
                subscription.IsArchived = true;
                subscription.IsActive = false;
                subscription.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscription.archive",
                    $"subscription:{subscriptionId}", new { subscription.Id, subscription.SubscriberId }, ct);
                return Results.NoContent();
            });
        }
        endpoints.MapPatch("/api/v2/subscribers/{id:long}", async (HttpContext http, long id,
            SetArchiveStateRequest request, WaterMeterDbContext db, CancellationToken ct) =>
        {
            if (request.IsArchived is null) return Results.BadRequest(new { message = "فیلد isArchived الزامی است." });
            if (request.IsArchived.Value) return Results.BadRequest(new { message = "برای آرشیو از DELETE استفاده کنید." });
            var scope = ApiAccessContext.Get(http);
            if (!scope.CanWrite && !scope.HasPermission("subscribers.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var subscriber = await ApiAccessContext.WithinScope(db.Subscribers, scope)
                .SingleOrDefaultAsync(item => item.Id == id && item.IsArchived, ct);
            if (subscriber is null) return Results.NotFound();
            subscriber.IsArchived = false;
            subscriber.UpdatedAt = DateTime.UtcNow;
            await db.Subscriptions.Where(item => item.SubscriberId == id && item.IsArchived)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.IsArchived, false)
                    .SetProperty(item => item.UpdatedAt, DateTime.UtcNow), ct);
            await db.SaveChangesAsync(ct);
            await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "subscriber.restore", $"subscriber:{id}", new { subscriber.Id }, ct);
            return Results.NoContent();
        });
        return endpoints;
    }

    private static async Task<long?> ResolveTenantIdAsync(WaterMeterDbContext db, ApiAccessScope scope,
        string? tenantCode, CancellationToken ct)
    {
        if (scope.TenantId is long tenantId) return tenantId;
        if (!scope.IsSystemAdministrator || string.IsNullOrWhiteSpace(tenantCode)) return null;
        var ids = await db.Tenants.AsNoTracking().Where(item => item.Code == tenantCode.Trim() &&
            item.Status == TenantStatus.Active).OrderBy(item => item.Id)
            .Select(item => item.Id).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    private static Task<bool> IsValidUnitAsync(WaterMeterDbContext db, ApiAccessScope scope,
        long tenantId, long? unitId, CancellationToken ct)
    {
        var effectiveOperatingUnitIds = scope.EffectiveOperatingUnitIds;
        return unitId is null
            ? Task.FromResult(scope.AllowedOperatingUnitIds is null && scope.ActiveOperatingUnitId is null)
            : db.OperatingUnits.AsNoTracking().AnyAsync(unit => unit.Id == unitId &&
            unit.TenantId == tenantId && !unit.IsArchived &&
            (scope.AllowedOperatingUnitIds == null || scope.AllowedOperatingUnitIds.Contains(unit.Id)) &&
            (effectiveOperatingUnitIds == null || effectiveOperatingUnitIds.Contains(unit.Id)), ct);
    }

    private static async Task<bool> HasDuplicateAccountsAsync(WaterMeterDbContext db, long tenantId,
        IEnumerable<string> accountNumbers, CancellationToken ct)
    {
        var numbers = accountNumbers.ToArray();
        if (numbers.Distinct(StringComparer.Ordinal).Count() != numbers.Length) return true;
        return await db.Subscriptions.AnyAsync(item => item.TenantId == tenantId &&
            numbers.Contains(item.AccountNumber), ct);
    }

    private static bool TryValidate(string? name, string? nationalId, string? phone,
        string? landlinePhone, string? mobilePhone, string? messagingPlatform,
        string? province, string? city, string? address, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200 || nationalId?.Length > 32 ||
            phone?.Length > 32 || landlinePhone?.Length > 32 || mobilePhone?.Length > 32 ||
            messagingPlatform?.Length > 64 || province?.Length > 100 || city?.Length > 100 || address?.Length > 1024)
        { error = "نام مشترک الزامی است و طول فیلدها نباید از محدودیت قرارداد بیشتر باشد."; return false; }
        return true;
    }

    private static bool TryValidateSubscriptions(IReadOnlyList<SubscriptionInput> subscriptions, out string? error)
    {
        error = null;
        if (subscriptions.Count > 20 || subscriptions.Any(item => !TryValidateAccount(item.AccountNumber, out _)))
        { error = "حداکثر ۲۰ اشتراک با شمارهٔ معتبر مجاز است."; return false; }
        return true;
    }

    private static bool TryValidateAccount(string? accountNumber, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(accountNumber) || accountNumber.Trim().Length > 64)
        { error = "شمارهٔ اشتراک الزامی و حداکثر ۶۴ نویسه است."; return false; }
        return true;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static SubscriberResponse ToResponse(Subscriber item) => new(item.Id, item.Name,
        item.NationalId, item.Phone, item.LandlinePhone, item.MobilePhone,
        item.MessagingPlatform, item.MessagingEnabled, item.Province, item.City,
        item.Address, item.OperatingUnitId, item.Subscriptions.Select(subscription =>
            new SubscriptionResponse(subscription.Id, subscription.AccountNumber,
                subscription.IsActive, subscription.OperatingUnitId)).ToArray());

    public sealed record SubscriptionInput(string AccountNumber, bool IsActive, long? OperatingUnitId = null);
    public sealed record SetArchiveStateRequest(bool? IsArchived);
    public sealed record CreateSubscriberRequest(string? Name, string? NationalId, string? Phone,
        bool MessagingEnabled, string? Province, string? City, string? Address, string? TenantCode,
        long? OperatingUnitId, List<SubscriptionInput>? Subscriptions, string? LandlinePhone = null,
        string? MobilePhone = null, string? MessagingPlatform = null);
    public sealed record UpdateSubscriberRequest(string? Name, string? NationalId, string? Phone,
        bool MessagingEnabled, string? Province, string? City, string? Address, long? OperatingUnitId,
        string? LandlinePhone = null, string? MobilePhone = null, string? MessagingPlatform = null);
    public sealed record CreateSubscriptionRequest(string? AccountNumber, bool IsActive, long? OperatingUnitId = null);
    public sealed record UpdateSubscriptionRequest(string? AccountNumber, bool IsActive);
    public sealed record SubscriberResponse(long Id, string Name, string? NationalId, string? Phone,
        string? LandlinePhone, string? MobilePhone, string? MessagingPlatform, bool MessagingEnabled,
        string? Province, string? City, string? Address, long? OperatingUnitId,
        SubscriptionResponse[] Subscriptions);
    public sealed record SubscriptionResponse(long Id, string AccountNumber, bool IsActive, long? OperatingUnitId);
}
