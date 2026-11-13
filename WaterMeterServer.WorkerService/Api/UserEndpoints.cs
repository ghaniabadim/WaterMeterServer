using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Data;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapGet("/auth/me", async (
                HttpContext http, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!TryGetBearer(http, out var token)) return Results.Unauthorized();

                var tokenHash = ApiAuthentication.HashAccessToken(token);
                var session = await db.ApiUserSessions.AsNoTracking()
                    .Include(item => item.User)
                    .ThenInclude(user => user.Tenant)
                    .Include(item => item.User)
                    .ThenInclude(user => user.RoleDefinition)
                    .SingleOrDefaultAsync(item => item.TokenHash == tokenHash &&
                        item.RevokedAt == null && item.ExpiresAt > DateTime.UtcNow, ct);
                if (session is null || !session.User.IsActive)
                    return Results.Unauthorized();

                var scope = ApiAccessContext.Get(http);
                var operatingUnitsQuery = db.OperatingUnits.AsNoTracking()
                    .Where(unit => !unit.IsArchived &&
                        (scope.TenantId == null || unit.TenantId == scope.TenantId));
                if (scope.AllowedOperatingUnitIds is { } allowedUnitIds)
                    operatingUnitsQuery = operatingUnitsQuery.Where(unit => allowedUnitIds.Contains(unit.Id));
                var operatingUnits = await operatingUnitsQuery
                    .OrderBy(unit => unit.Name)
                    .Select(unit => new CurrentOperatingUnitResponse(
                        unit.Id, unit.Name, unit.ParentId, unit.Tenant.Code))
                    .ToListAsync(ct);

                return Results.Ok(new CurrentUserResponse(
                    session.User.Id,
                    session.User.Username,
                    session.User.RoleDefinition?.Code ?? session.User.Role.ToString(),
                    session.User.FullName,
                    session.User.NationalId,
                    session.User.MobilePhone,
                    session.User.Province,
                    session.User.City,
                    session.User.Address,
                    session.User.Tenant is null
                        ? null
                        : new CurrentTenantResponse(
                            session.User.Tenant.Id,
                            session.User.Tenant.Code,
                            session.User.Tenant.Name),
                    session.ExpiresAt,
                    operatingUnits,
                    scope.ActiveOperatingUnitId));
            });

            api.MapPut("/auth/profile", async (
                HttpContext http, UpdateOwnProfileRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!TryGetBearer(http, out var token)) return Results.Unauthorized();
                if (!TryValidateProfile(request.FullName, request.NationalId, request.MobilePhone,
                        request.Province, request.City, request.Address, requireFullName: true,
                        requireMobilePhone: true, out var error))
                    return Results.BadRequest(new { message = error });

                var tokenHash = ApiAuthentication.HashAccessToken(token);
                var session = await db.ApiUserSessions.Include(item => item.User)
                    .SingleOrDefaultAsync(item => item.TokenHash == tokenHash && item.RevokedAt == null &&
                        item.ExpiresAt > DateTime.UtcNow, ct);
                if (session is null || !session.User.IsActive) return Results.Unauthorized();

                var user = session.User;
                user.FullName = request.FullName!.Trim();
                user.NationalId = Normalize(request.NationalId);
                user.MobilePhone = request.MobilePhone!.Trim();
                user.Province = Normalize(request.Province);
                user.City = Normalize(request.City);
                user.Address = Normalize(request.Address);
                user.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "auth.profile_update", $"user:{user.Id}",
                    new { userId = user.Id, personalProfileUpdated = true }, ct);
                return Results.Ok(new UserProfileResponse(user.FullName, user.NationalId,
                    user.MobilePhone, user.Province, user.City, user.Address));
            });

            api.MapPost("/auth/logout", async (
                HttpContext http, WaterMeterDbContext db, CancellationToken ct) =>
            {
                if (!TryGetBearer(http, out var token)) return Results.NoContent();
                var tokenHash = ApiAuthentication.HashAccessToken(token);
                var session = await db.ApiUserSessions
                    .SingleOrDefaultAsync(item => item.TokenHash == tokenHash && item.RevokedAt == null, ct);
                if (session is null) return Results.NoContent();
                session.RevokedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "auth.logout", $"user:{session.UserId}", new { session.UserId }, ct);
                return Results.NoContent();
            });

            api.MapPost("/auth/password", async (
                HttpContext http, ChangeOwnPasswordRequest request, WaterMeterDbContext db,
                ApiAuthentication auth, CancellationToken ct) =>
            {
                if (!TryGetBearer(http, out var token)) return Results.Unauthorized();
                if (string.IsNullOrEmpty(request.CurrentPassword) ||
                    string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length is < 12 or > 256)
                    return Results.BadRequest(new { message = "گذرواژهٔ فعلی الزامی است و گذرواژهٔ جدید باید ۱۲ تا ۲۵۶ نویسه باشد." });

                var tokenHash = ApiAuthentication.HashAccessToken(token);
                var session = await db.ApiUserSessions.Include(item => item.User)
                    .SingleOrDefaultAsync(item => item.TokenHash == tokenHash && item.RevokedAt == null &&
                        item.ExpiresAt > DateTime.UtcNow, ct);
                if (session is null || !session.User.IsActive ||
                    auth.VerifyPassword(session.User, request.CurrentPassword) == Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
                    return Results.Unauthorized();

                session.User.PasswordHash = auth.HashPassword(session.User, request.NewPassword);
                session.User.UpdatedAt = DateTime.UtcNow;
                await db.ApiUserSessions.Where(item => item.UserId == session.UserId && item.RevokedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "auth.password_change", session.User.Username,
                    new { userId = session.UserId, sessionsRevoked = true }, ct);
                return Results.NoContent();
            });

            api.MapGet("/users", async (
                HttpContext http, WaterMeterDbContext db, int? limit, int? offset, CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                int pageSize = limit ?? 100;
                int pageOffset = offset ?? 0;
                if (pageSize is < 1 or > 200 || pageOffset < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });
                var usersQuery = db.ApiUsers.AsNoTracking();
                int total = await usersQuery.CountAsync(ct);
                var users = await usersQuery
                    .Include(user => user.OperatingUnitAssignments)
                    .Include(user => user.RoleDefinition)
                    .OrderBy(user => user.NormalizedUsername)
                    .Skip(pageOffset)
                    .Take(pageSize)
                    .Select(user => new UserResponse(
                        user.Id, user.Username, user.RoleDefinition == null ? user.Role.ToString() : user.RoleDefinition.Code, user.Tenant == null ? null : user.Tenant.Code,
                        user.FullName, user.NationalId, user.MobilePhone, user.Province, user.City, user.Address,
                        user.IsActive, user.CreatedAt, user.UpdatedAt, user.LastLoginAt,
                        user.OperatingUnitAssignments.Select(assignment => assignment.OperatingUnitId).ToArray()))
                    .ToListAsync(ct);
                http.Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Ok(users);
            });

            api.MapPost("/users", async (
                HttpContext http, CreateUserRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateProfile(request.FullName, request.NationalId, request.MobilePhone,
                        request.Province, request.City, request.Address, requireFullName: false,
                        requireMobilePhone: false, out var profileError))
                    return Results.BadRequest(new { message = profileError });
                if (!TryValidateIdentity(request.Username, request.Password, request.Role, out var legacyRole, out var error))
                    return Results.BadRequest(new { message = error });
                var roleDefinition = await ResolveRoleDefinitionAsync(db, request.Role, legacyRole, ct);
                if (roleDefinition is null) return Results.BadRequest(new { message = "نقش کاربر معتبر نیست." });
                var role = ToLegacyRole(roleDefinition.Code, legacyRole);

                string username = request.Username!.Trim();
                string normalizedUsername = ApiAuthentication.NormalizeUsername(username);
                if (await db.ApiUsers.AnyAsync(user => user.NormalizedUsername == normalizedUsername, ct))
                    return Results.Conflict(new { message = "نام کاربری قبلاً ثبت شده است." });

                long? tenantId = await ResolveTenantIdAsync(db, role, request.TenantCode, ct);
                if (role != ApiRole.SystemAdministrator && tenantId is null)
                    return Results.BadRequest(new { message = "برای نقش tenant باید کد tenant فعال و یکتا باشد." });
                if (role == ApiRole.SystemAdministrator && !string.IsNullOrWhiteSpace(request.TenantCode))
                    return Results.BadRequest(new { message = "مدیر سیستم نباید به tenant محدود شود." });
                var operatingUnitIds = await ResolveOperatingUnitIdsAsync(
                    db, role, tenantId, request.OperatingUnitIds, ct);
                if (operatingUnitIds is null)
                    return Results.BadRequest(new { message = "واحدهای بهره‌برداری باید فعال و متعلق به tenant کاربر باشند." });

                var auth = http.RequestServices.GetRequiredService<ApiAuthentication>();
                var user = new ApiUser
                {
                    Username = username,
                    NormalizedUsername = normalizedUsername,
                    Role = role,
                    RoleDefinitionId = roleDefinition.Id,
                    TenantId = tenantId,
                    FullName = Normalize(request.FullName),
                    NationalId = Normalize(request.NationalId),
                    MobilePhone = Normalize(request.MobilePhone),
                    Province = Normalize(request.Province),
                    City = Normalize(request.City),
                    Address = Normalize(request.Address),
                    OperatingUnitAssignments = operatingUnitIds.Select(id => new ApiUserOperatingUnit
                    {
                        OperatingUnitId = id
                    }).ToList(),
                    PasswordHash = string.Empty,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                user.PasswordHash = auth.HashPassword(user, request.Password!);
                db.ApiUsers.Add(user);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException exception) when (IsUniqueViolation(exception))
                {
                    return Results.Conflict(new { message = "نام کاربری قبلاً ثبت شده است." });
                }

                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "user.create", username,
                        new { userId = user.Id, role = roleDefinition.Code, tenantId }, ct);
                return Results.Created($"/api/v1/users/{user.Id}", ToResponse(user));
            });

            api.MapPut("/users/{id:long}", async (
                HttpContext http, long id, UpdateUserRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateProfile(request.FullName, request.NationalId, request.MobilePhone,
                        request.Province, request.City, request.Address, requireFullName: false,
                        requireMobilePhone: false, out var profileError))
                    return Results.BadRequest(new { message = profileError });
                if (!Enum.TryParse<ApiRole>(request.Role, true, out var requestedLegacyRole) || !Enum.IsDefined(requestedLegacyRole))
                    requestedLegacyRole = ApiRole.TenantReader;

                await using var transaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable, ct);
                var user = await db.ApiUsers.Include(item => item.Tenant)
                    .Include(item => item.RoleDefinition)
                    .SingleOrDefaultAsync(item => item.Id == id, ct);
                if (user is null) return Results.NotFound();
                var roleDefinition = await ResolveRoleDefinitionAsync(db, request.Role, requestedLegacyRole, ct);
                if (roleDefinition is null) return Results.BadRequest(new { message = "نقش کاربر معتبر نیست." });
                var role = ToLegacyRole(roleDefinition.Code, requestedLegacyRole);

                long? tenantId = await ResolveTenantIdAsync(db, role, request.TenantCode, ct);
                if (role != ApiRole.SystemAdministrator && tenantId is null)
                    return Results.BadRequest(new { message = "برای نقش tenant باید کد tenant فعال و یکتا باشد." });
                if (role == ApiRole.SystemAdministrator && !string.IsNullOrWhiteSpace(request.TenantCode))
                    return Results.BadRequest(new { message = "مدیر سیستم نباید به tenant محدود شود." });
                var operatingUnitIds = await ResolveOperatingUnitIdsAsync(
                    db, role, tenantId, request.OperatingUnitIds, ct);
                if (operatingUnitIds is null)
                    return Results.BadRequest(new { message = "واحدهای بهره‌برداری باید فعال و متعلق به tenant کاربر باشند." });

                bool removesSystemAdmin = user.IsActive && user.Role == ApiRole.SystemAdministrator &&
                    (!request.IsActive || role != ApiRole.SystemAdministrator);
                if (removesSystemAdmin && await db.ApiUsers.CountAsync(
                        item => item.IsActive && item.Role == ApiRole.SystemAdministrator, ct) <= 1)
                    return Results.Conflict(new { message = "آخرین مدیر سیستم را نمی‌توان غیرفعال یا تنزل نقش داد." });

                user.Role = role;
                user.RoleDefinitionId = roleDefinition.Id;
                user.TenantId = tenantId;
                user.IsActive = request.IsActive;
                if (request.FullName is not null) user.FullName = Normalize(request.FullName);
                if (request.NationalId is not null) user.NationalId = Normalize(request.NationalId);
                if (request.MobilePhone is not null) user.MobilePhone = Normalize(request.MobilePhone);
                if (request.Province is not null) user.Province = Normalize(request.Province);
                if (request.City is not null) user.City = Normalize(request.City);
                if (request.Address is not null) user.Address = Normalize(request.Address);
                user.UpdatedAt = DateTime.UtcNow;
                await db.ApiUserOperatingUnits.Where(assignment => assignment.ApiUserId == id)
                    .ExecuteDeleteAsync(ct);
                user.OperatingUnitAssignments = operatingUnitIds.Select(unitId => new ApiUserOperatingUnit
                {
                    ApiUserId = id,
                    OperatingUnitId = unitId
                }).ToList();
                db.ApiUserOperatingUnits.AddRange(user.OperatingUnitAssignments);
                await db.ApiUserSessions.Where(session => session.UserId == id && session.RevokedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(session => session.RevokedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "user.update", user.Username,
                    new { userId = user.Id, role = roleDefinition.Code, tenantId, user.IsActive, sessionsRevoked = true }, ct);
                return Results.Ok(ToResponse(user));
            });

            api.MapPost("/users/{id:long}/password", async (
                HttpContext http, long id, ChangeUserPasswordRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!IsValidPassword(request.Password))
                    return Results.BadRequest(new { message = "گذرواژه باید بین ۱۲ تا ۲۵۶ نویسه باشد." });

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var user = await db.ApiUsers.SingleOrDefaultAsync(item => item.Id == id, ct);
                if (user is null) return Results.NotFound();
                var auth = http.RequestServices.GetRequiredService<ApiAuthentication>();
                user.PasswordHash = auth.HashPassword(user, request.Password!);
                user.UpdatedAt = DateTime.UtcNow;
                await db.ApiUserSessions.Where(session => session.UserId == id && session.RevokedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(session => session.RevokedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "user.password_change", user.Username,
                    new { userId = user.Id, sessionsRevoked = true }, ct);
                return Results.NoContent();
            });
        }

        return endpoints;
    }

    private static bool IsSystemAdministrator(HttpContext http) =>
        ApiAccessContext.Get(http) is { IsSystemAdministrator: true } scope && scope.HasPermission("users.manage");

    private static bool TryGetBearer(HttpContext http, out string token)
    {
        token = string.Empty;
        var authorization = http.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        token = authorization["Bearer ".Length..].Trim();
        return token.Length > 0 && token.Length <= 128;
    }

    private static bool TryValidateIdentity(
        string? username, string? password, string? roleText,
        out ApiRole role, out string? error)
    {
        var candidate = username?.Trim();
        role = default;
        error = null;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length is < 3 or > 64 ||
            candidate.Any(character => !char.IsAsciiLetterOrDigit(character) &&
                character is not ('.' or '_' or '-' or '@' or '+')))
        {
            error = "نام کاربری باید ۳ تا ۶۴ نویسه و فقط شامل حروف/ارقام لاتین و . _ - @ + باشد.";
            return false;
        }
        if (!IsValidPassword(password))
        {
            error = "گذرواژه باید بین ۱۲ تا ۲۵۶ نویسه باشد.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(roleText) || roleText.Trim().Length > 64 ||
            roleText.Trim().Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
        {
            error = "نقش کاربر معتبر نیست.";
            return false;
        }
        if (!Enum.TryParse(roleText, true, out role) || !Enum.IsDefined(role))
            role = ApiRole.TenantReader;
        return true;
    }

    private static async Task<RoleDefinition?> ResolveRoleDefinitionAsync(
        WaterMeterDbContext db, string? roleText, ApiRole legacyRole, CancellationToken ct)
    {
        var code = roleText?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(code)) return null;
        var role = await db.RoleDefinitions.SingleOrDefaultAsync(x => x.Code == code, ct);
        return role;
    }

    private static ApiRole ToLegacyRole(string code, ApiRole fallback) => code switch
    {
        "admin" => ApiRole.SystemAdministrator,
        "customer" => ApiRole.TenantReader,
        _ => fallback == ApiRole.SystemAdministrator ? ApiRole.TenantOperator : fallback
    };

    private static bool IsValidPassword(string? password) =>
        !string.IsNullOrEmpty(password) && password.Length is >= 12 and <= 256;

    private static async Task<long?> ResolveTenantIdAsync(
        WaterMeterDbContext db, ApiRole role, string? tenantCode, CancellationToken ct)
    {
        if (role == ApiRole.SystemAdministrator || string.IsNullOrWhiteSpace(tenantCode))
            return null;
        var ids = await db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Code == tenantCode.Trim() && tenant.Status == TenantStatus.Active)
            .OrderBy(tenant => tenant.Id)
            .Select(tenant => tenant.Id)
            .Take(2)
            .ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    private static async Task<long[]?> ResolveOperatingUnitIdsAsync(
        WaterMeterDbContext db, ApiRole role, long? tenantId, long[]? requestedIds, CancellationToken ct)
    {
        var ids = (requestedIds ?? Array.Empty<long>()).Distinct().ToArray();
        if (requestedIds is not null && ids.Length != requestedIds.Length)
            return null;
        if (role == ApiRole.SystemAdministrator)
            return ids.Length == 0 ? ids : null;
        if (tenantId is not long scopedTenantId || ids.Any(id => id <= 0))
            return null;
        if (ids.Length == 0)
            return ids;
        var activeIds = await db.OperatingUnits.AsNoTracking()
            .Where(unit => ids.Contains(unit.Id) && unit.TenantId == scopedTenantId && !unit.IsArchived)
            .Select(unit => unit.Id)
            .ToListAsync(ct);
        return activeIds.Count == ids.Length ? ids.Order().ToArray() : null;
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static bool TryValidateProfile(string? fullName, string? nationalId, string? mobilePhone,
        string? province, string? city, string? address, bool requireFullName,
        bool requireMobilePhone, out string? error)
    {
        error = null;
        if (requireFullName && string.IsNullOrWhiteSpace(fullName) || fullName?.Trim().Length > 200 ||
            requireMobilePhone && string.IsNullOrWhiteSpace(mobilePhone) || nationalId?.Length > 32 ||
            mobilePhone?.Length > 32 || province?.Length > 100 || city?.Length > 100 || address?.Length > 1024)
        {
            error = "نام الزامی است؛ طول نام حداکثر ۲۰۰، شناسهٔ ملی و تلفن همراه ۳۲، استان و شهر ۱۰۰ و نشانی ۱۰۲۴ نویسه است.";
            return false;
        }
        return true;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static UserResponse ToResponse(ApiUser user) => new(
        user.Id, user.Username, user.RoleDefinition?.Code ?? user.Role.ToString(), user.Tenant?.Code,
        user.FullName, user.NationalId, user.MobilePhone, user.Province, user.City, user.Address,
        user.IsActive, user.CreatedAt, user.UpdatedAt, user.LastLoginAt,
        user.OperatingUnitAssignments.Select(assignment => assignment.OperatingUnitId).ToArray());

    public sealed record CreateUserRequest(
        string? Username, string? Password, string? Role, string? TenantCode, long[]? OperatingUnitIds,
        string? FullName = null, string? NationalId = null, string? MobilePhone = null,
        string? Province = null, string? City = null, string? Address = null);
    public sealed record UpdateUserRequest(
        string? Role, string? TenantCode, bool IsActive, long[]? OperatingUnitIds,
        string? FullName = null, string? NationalId = null, string? MobilePhone = null,
        string? Province = null, string? City = null, string? Address = null);
    public sealed record ChangeUserPasswordRequest(string? Password);
    public sealed record ChangeOwnPasswordRequest(string? CurrentPassword, string? NewPassword);
    public sealed record UpdateOwnProfileRequest(string? FullName, string? NationalId,
        string? MobilePhone, string? Province, string? City, string? Address);
    private sealed record UserProfileResponse(string FullName, string? NationalId,
        string MobilePhone, string? Province, string? City, string? Address);
    private sealed record CurrentUserResponse(
        long Id, string Username, string Role, string? FullName, string? NationalId,
        string? MobilePhone, string? Province, string? City, string? Address,
        CurrentTenantResponse? Tenant, DateTime ExpiresAt,
        IReadOnlyList<CurrentOperatingUnitResponse> OperatingUnits, long? ActiveOperatingUnitId);
    private sealed record CurrentTenantResponse(long Id, string Code, string Name);
    private sealed record CurrentOperatingUnitResponse(long Id, string Name, long? ParentId, string TenantCode);
    private sealed record UserResponse(
        long Id, string Username, string Role, string? TenantCode, string? FullName,
        string? NationalId, string? MobilePhone, string? Province, string? City, string? Address, bool IsActive,
        DateTime CreatedAt, DateTime UpdatedAt, DateTime? LastLoginAt, long[] OperatingUnitIds);
}
