using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class TenantEndpoints
{
    public static IEndpointRouteBuilder MapTenantEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {
            api.MapGet("/tenants", async (HttpContext http, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                var tenants = await db.Tenants.AsNoTracking().OrderBy(item => item.Name)
                    .Select(item => new TenantResponse(item.Id, item.Code, item.Name,
                        item.ParentId, item.Status.ToString(), item.TimeZone, item.CreatedAt))
                    .ToListAsync(ct);
                return Results.Ok(tenants);
            });

            api.MapPost("/tenants", async (HttpContext http, TenantRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!IsValid(request)) return InvalidRequest();
                string code = request.Code!.Trim();
                if (await db.Tenants.AnyAsync(item => item.Code == code, ct))
                    return Results.Conflict(new { message = "کد Tenant تکراری است." });
                if (request.ParentId is long parentId &&
                    !await db.Tenants.AnyAsync(item => item.Id == parentId && item.Status == TenantStatus.Active, ct))
                    return Results.BadRequest(new { message = "Tenant والد باید فعال و موجود باشد." });

                var tenant = new Tenant
                {
                    Code = code,
                    Name = request.Name!.Trim(),
                    ParentId = request.ParentId,
                    Status = ParseStatus(request.Status!),
                    TimeZone = request.TimeZone!.Trim(),
                    CreatedAt = DateTime.UtcNow
                };
                db.Tenants.Add(tenant);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                    { SqlState: PostgresErrorCodes.UniqueViolation })
                { return Results.Conflict(new { message = "کد Tenant تکراری است." }); }

                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "tenant.create",
                    $"tenant:{tenant.Id}", new { tenant.Id, tenant.Code, tenant.ParentId }, ct);
                return Results.Created(ApiResourceLocation.For(http, $"tenants/{tenant.Id}"), ToResponse(tenant));
            });

            api.MapPut("/tenants/{id:long}", async (HttpContext http, long id, TenantRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!IsValid(request)) return InvalidRequest();
                var tenant = await db.Tenants.SingleOrDefaultAsync(item => item.Id == id, ct);
                if (tenant is null) return Results.NotFound();
                string code = request.Code!.Trim();
                if (await db.Tenants.AnyAsync(item => item.Id != id && item.Code == code, ct))
                    return Results.Conflict(new { message = "کد Tenant تکراری است." });
                if (request.ParentId == id || (request.ParentId is long parentId &&
                    !await db.Tenants.AnyAsync(item => item.Id == parentId && item.Status == TenantStatus.Active, ct)))
                    return Results.BadRequest(new { message = "Tenant والد باید فعال و متفاوت از خود Tenant باشد." });
                if (request.ParentId is long candidate && await WouldCreateCycleAsync(db, id, candidate, ct))
                    return Results.BadRequest(new { message = "این تغییر باعث ایجاد چرخه در سلسله‌مراتب Tenant می‌شود." });

                tenant.Code = code;
                tenant.Name = request.Name!.Trim();
                tenant.ParentId = request.ParentId;
                tenant.Status = ParseStatus(request.Status!);
                tenant.TimeZone = request.TimeZone!.Trim();
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                    { SqlState: PostgresErrorCodes.UniqueViolation })
                { return Results.Conflict(new { message = "کد Tenant تکراری است." }); }

                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "tenant.update",
                    $"tenant:{id}", new { tenant.Id, tenant.Code, tenant.ParentId, tenant.Status }, ct);
                return Results.Ok(ToResponse(tenant));
            });
        }
        return endpoints;
    }

    private static bool IsValid(TenantRequest request) =>
        !string.IsNullOrWhiteSpace(request.Code) && request.Code.Trim().Length <= 128 &&
        !string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length <= 256 &&
        Enum.TryParse<TenantStatus>(request.Status, true, out _) &&
        !string.IsNullOrWhiteSpace(request.TimeZone) && request.TimeZone.Trim().Length <= 128 &&
        DateTimeZoneProviders.Tzdb.GetZoneOrNull(request.TimeZone.Trim()) is not null;

    private static TenantStatus ParseStatus(string status) => Enum.Parse<TenantStatus>(status, true);

    private static IResult InvalidRequest() => Results.BadRequest(new
    {
        message = "کد، نام، وضعیت یا منطقهٔ زمانی Tenant معتبر نیست."
    });

    private static TenantResponse ToResponse(Tenant tenant) => new(tenant.Id, tenant.Code,
        tenant.Name, tenant.ParentId, tenant.Status.ToString(), tenant.TimeZone, tenant.CreatedAt);

    private static async Task<bool> WouldCreateCycleAsync(
        WaterMeterDbContext db, long tenantId, long proposedParentId, CancellationToken ct)
    {
        var visited = new HashSet<long>();
        long? currentId = proposedParentId;
        while (currentId is long value)
        {
            if (value == tenantId || !visited.Add(value)) return true;
            currentId = await db.Tenants.AsNoTracking().Where(item => item.Id == value)
                .Select(item => item.ParentId).SingleOrDefaultAsync(ct);
        }
        return false;
    }

    public sealed record TenantRequest(string? Code, string? Name, long? ParentId,
        string? Status, string? TimeZone);
    public sealed record TenantResponse(long Id, string Code, string Name, long? ParentId,
        string Status, string TimeZone, DateTime CreatedAt);
}
