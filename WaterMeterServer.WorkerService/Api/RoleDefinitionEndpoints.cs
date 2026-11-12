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
    public static IEndpointRouteBuilder MapRoleDefinitionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapGet("/roles", async (HttpContext http, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).HasPermission("roles.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var roles = await db.RoleDefinitions.AsNoTracking().OrderBy(x => x.Id)
                    .Select(x => new { x.Id, x.Code, x.Name, x.IsProtected, x.Permissions }).ToListAsync(ct);
                return Results.Ok(roles);
            });
            api.MapPost("/roles", async (HttpContext http, RoleRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).HasPermission("roles.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!Valid(request)) return Results.BadRequest(new { message = "کد یا نام نقش معتبر نیست." });
                var role = new RoleDefinition { Code = request.Code!.Trim().ToLowerInvariant(), Name = request.Name!.Trim(), Permissions = NormalizePermissions(request.Permissions) };
                db.RoleDefinitions.Add(role);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                { return Results.Conflict(new { message = "کد نقش تکراری است." }); }
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "role.create", role.Code, new { role.Id, role.Name }, ct);
                return Results.Created($"/api/v1/roles/{role.Id}", new { role.Id, role.Code, role.Name, role.IsProtected, role.Permissions });
            });
            api.MapPut("/roles/{id:long}", async (HttpContext http, long id, RoleRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).HasPermission("roles.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!Valid(request)) return Results.BadRequest(new { message = "کد یا نام نقش معتبر نیست." });
                var role = await db.RoleDefinitions.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (role is null) return Results.NotFound();
                var code = request.Code!.Trim().ToLowerInvariant();
                if (role.IsProtected && role.Code != code) return Results.Conflict(new { message = "کد نقش محافظت‌شده تغییر نمی‌کند." });
                role.Code = code;
                role.Name = request.Name!.Trim();
                role.Permissions = NormalizePermissions(request.Permissions);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                { return Results.Conflict(new { message = "کد نقش تکراری است." }); }
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "role.update", role.Code, new { role.Id, role.Name }, ct);
                return Results.Ok(new { role.Id, role.Code, role.Name, role.IsProtected, role.Permissions });
            });
            api.MapDelete("/roles/{id:long}", async (HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).HasPermission("roles.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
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
        !string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length <= 160;

    private static string[] NormalizePermissions(string[]? permissions) =>
        (permissions ?? Array.Empty<string>()).Select(x => x?.Trim().ToLowerInvariant())
            .Where(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 80)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray()!;

    public sealed record RoleRequest(string? Code, string? Name, string[]? Permissions);
}
