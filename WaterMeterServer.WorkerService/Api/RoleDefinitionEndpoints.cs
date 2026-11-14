using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class RoleDefinitionEndpoints
{
    private static readonly string[] SupportedPermissions =
    [
        "data.read", "data.write", "users.manage", "roles.manage", "meters.manage",
        "subscribers.manage", "operating-units.manage", "commands.read", "commands.write",
        "firmware.manage", "audit.read"
    ];
    private static readonly string[] ProtectedRoleRequiredPermissions = ["roles.manage", "users.manage"];

    public static IEndpointRouteBuilder MapRoleDefinitionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapGet("/roles", async (HttpContext http, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!CanManageRoles(ApiAccessContext.Get(http))) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var roles = await db.RoleDefinitions.AsNoTracking().OrderBy(x => x.Id)
                    .Select(x => new { x.Id, x.Code, x.Name, x.IsProtected, x.Permissions }).ToListAsync(ct);
                return Results.Ok(roles);
            });
            api.MapGet("/permissions", (HttpContext http) =>
            {
                if (!CanManageRoles(ApiAccessContext.Get(http)))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                return Results.Ok(SupportedPermissions.Select(code => new
                {
                    code,
                    name = code switch
                    {
                        "data.read" => "مشاهدهٔ داده‌ها",
                        "data.write" => "ایجاد و ویرایش داده‌ها",
                        "users.manage" => "مدیریت کاربران",
                        "roles.manage" => "مدیریت نقش‌ها",
                        "meters.manage" => "مدیریت کنتورها",
                        "subscribers.manage" => "مدیریت مشترکین",
                        "operating-units.manage" => "مدیریت مناطق بهره‌برداری",
                        "commands.read" => "درخواست قرائت از کنتور",
                        "commands.write" => "ارسال فرمان نوشتن به کنتور",
                        "firmware.manage" => "مدیریت ارتقای Firmware",
                        "audit.read" => "مشاهدهٔ رخدادهای ممیزی",
                        _ => code
                    }
                }));
            });
            api.MapPost("/roles", async (HttpContext http, RoleRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!CanManageRoles(ApiAccessContext.Get(http))) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!Valid(request)) return Results.BadRequest(new { message = "کد، نام یا مجوز نقش معتبر نیست." });
                var permissions = NormalizePermissions(request.Permissions);
                if (!CanGrant(ApiAccessContext.Get(http), permissions))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var role = new RoleDefinition { Code = request.Code!.Trim().ToLowerInvariant(), Name = request.Name!.Trim(), Permissions = permissions };
                db.RoleDefinitions.Add(role);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                { return Results.Conflict(new { message = "کد نقش تکراری است." }); }
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "role.create", role.Code, new { role.Id, role.Name }, ct);
                return Results.Created($"/api/v1/roles/{role.Id}", new { role.Id, role.Code, role.Name, role.IsProtected, role.Permissions });
            });
            api.MapPut("/roles/{id:long}", async (HttpContext http, long id, RoleRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!CanManageRoles(ApiAccessContext.Get(http))) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!Valid(request)) return Results.BadRequest(new { message = "کد، نام یا مجوز نقش معتبر نیست." });
                var role = await db.RoleDefinitions.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (role is null) return Results.NotFound();
                var code = request.Code!.Trim().ToLowerInvariant();
                if (role.IsProtected && role.Code != code) return Results.Conflict(new { message = "کد نقش محافظت‌شده تغییر نمی‌کند." });
                var permissions = request.Permissions is null ? role.Permissions : NormalizePermissions(request.Permissions);
                if (role.IsProtected && ProtectedRoleRequiredPermissions.Any(required =>
                        !permissions.Contains(required, StringComparer.OrdinalIgnoreCase)))
                    return Results.Conflict(new
                    {
                        message = "نقش محافظت‌شده باید مجوزهای roles.manage و users.manage را حفظ کند."
                    });
                if (!CanGrant(ApiAccessContext.Get(http), permissions))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                role.Code = code;
                role.Name = request.Name!.Trim();
                role.Permissions = permissions;
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                { return Results.Conflict(new { message = "کد نقش تکراری است." }); }
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "role.update", role.Code, new { role.Id, role.Name }, ct);
                return Results.Ok(new { role.Id, role.Code, role.Name, role.IsProtected, role.Permissions });
            });
            api.MapDelete("/roles/{id:long}", async (HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!CanManageRoles(ApiAccessContext.Get(http))) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var role = await db.RoleDefinitions.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (role is null) return Results.NotFound();
                if (role.IsProtected) return Results.Conflict(new { message = "نقش محافظت‌شده حذف نمی‌شود." });
                if (await db.ApiUsers.AnyAsync(user => user.RoleDefinitionId == id, ct))
                    return Results.Conflict(new { message = "نقش به کاربر اختصاص دارد و حذف نمی‌شود." });
                db.RoleDefinitions.Remove(role);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "role.delete", role.Code, new { role.Id, role.Name }, ct);
                return Results.NoContent();
            });
        }
        return endpoints;
    }

    private static bool Valid(RoleRequest request) =>
        !string.IsNullOrWhiteSpace(request.Code) && request.Code.Trim().Length <= 64 &&
        request.Code.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        !string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length <= 160 &&
        (request.Permissions is null || request.Permissions.Length <= 64 &&
            request.Permissions.All(permission => !string.IsNullOrWhiteSpace(permission) &&
                SupportedPermissions.Contains(permission.Trim(), StringComparer.OrdinalIgnoreCase)));

    private static string[] NormalizePermissions(string[]? permissions) =>
        (permissions ?? Array.Empty<string>()).Select(x => x?.Trim().ToLowerInvariant())
            .Where(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 80)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray()!;

    private static bool CanGrant(WaterMeterServer.Domain.Models.ApiAccessScope scope, IEnumerable<string> permissions)
    {
        if (scope.IsSystemAdministrator)
            return true;
        var grants = scope.Permissions;
        var available = grants ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return permissions.All(available.Contains);
    }

    private static bool CanManageRoles(WaterMeterServer.Domain.Models.ApiAccessScope scope) =>
        scope.IsSystemAdministrator && scope.HasPermission("roles.manage");

    public sealed record RoleRequest(string? Code, string? Name, string[]? Permissions);
}
