using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Data;
using System.Security.Cryptography;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class UserEndpoints
{
    private const string PasswordPolicyMessage =
        "گذرواژه باید ۸ تا ۲۵۶ نویسه و شامل حرف کوچک، حرف بزرگ، عدد و نماد باشد.";

    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var (api, isV2) in new[]
        {
            (endpoints.MapGroup("/api"), false),
            (endpoints.MapGroup("/api/v1"), false),
            (endpoints.MapGroup("/api/v2"), true)
        })
        {
            api.MapPost("/auth/register", async (
                HttpContext http, PublicRegistrationRequest request, WaterMeterDbContext db,
                ApiAuthentication auth, CancellationToken ct) =>
            {
                if (!TryValidateIdentity(request.Username, request.Password, "customer", out _, out var error))
                    return Results.BadRequest(new { message = error });
                if (!TryValidateProfile(request.FullName, null, request.MobilePhone, null, null, null, null,
                        requireFullName: true, requireMobilePhone: true, out var profileError))
                    return Results.BadRequest(new { message = profileError });
                string username = request.Username!.Trim();
                string normalized = ApiAuthentication.NormalizeUsername(username);
                if (await db.ApiUsers.AnyAsync(user => user.NormalizedUsername == normalized, ct))
                    return Results.Conflict(new { message = "نام کاربری قبلاً ثبت شده است." });
                var roleDefinition = await ResolveRoleDefinitionAsync(db, "customer", ApiRole.TenantReader, ct);
                if (roleDefinition is null)
                    return Results.Problem("کاتالوگ نقش‌ها برای ثبت‌نام آماده نیست.", statusCode: 503);
                long? tenantId = await ResolveTenantIdAsync(db, ApiRole.TenantReader, request.TenantCode, ct);
                if (tenantId is null)
                    return Results.BadRequest(new { message = "کد tenant فعال و معتبر الزامی است." });
                var user = new ApiUser
                {
                    Username = username, NormalizedUsername = normalized,
                    PasswordHash = string.Empty, Role = ApiRole.TenantReader,
                    RoleDefinitionId = roleDefinition.Id, TenantId = tenantId,
                    FullName = request.FullName!.Trim(), MobilePhone = request.MobilePhone!.Trim(),
                    IsActive = false, IsPendingReview = true, IsArchived = false,
                    MustChangePassword = false,
                    TenantAssignments = [new ApiUserTenant { TenantId = tenantId.Value }],
                    CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
                };
                user.PasswordHash = auth.HashPassword(user, request.Password!);
                db.ApiUsers.Add(user);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException exception) when (IsUniqueViolation(exception))
                { return Results.Conflict(new { message = "نام کاربری قبلاً ثبت شده است." }); }
                db.SystemEventLogs.Add(new SystemEventLog
                {
                    Level = WaterMeterServer.Domain.Entities.LogLevel.Info,
                    Category = "ApiAudit",
                    Message = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        action = "user.register", userId = user.Id, pendingReview = true,
                        clientIp = http.Connection.RemoteIpAddress?.ToString(), traceId = http.TraceIdentifier
                    }),
                    Timestamp = DateTime.UtcNow
                });
                await db.SaveChangesAsync(ct);
                return Results.Accepted(ApiResourceLocation.For(http, $"users/{user.Id}"),
                    new { user.Id, status = "pendingReview" });
            }).RequireRateLimiting("api-login");

            Func<HttpContext, WaterMeterDbContext, CancellationToken, Task<IResult>> getCurrentUserAsync = async (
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
                if (session is null || !session.User.IsActive || session.User.IsPendingReview || session.User.IsArchived)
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
                var tenantRows = await db.Tenants.AsNoTracking()
                    .Where(tenant => tenant.Status == TenantStatus.Active)
                    .Select(tenant => new { tenant.Id, tenant.Code, tenant.Name, tenant.ParentId })
                    .ToListAsync(ct);
                var availableTenantIds = scope.IsSystemAdministrator
                    ? tenantRows.Select(tenant => tenant.Id).ToHashSet()
                    : (await db.ApiUserTenants.AsNoTracking()
                        .Where(item => item.ApiUserId == session.UserId)
                        .Select(item => item.TenantId).ToListAsync(ct)).ToHashSet();
                if (!scope.IsSystemAdministrator && availableTenantIds.Count == 0 && session.User.TenantId is long legacyTenantId)
                    availableTenantIds.Add(legacyTenantId);
                bool addedTenant;
                do
                {
                    addedTenant = false;
                    foreach (var tenant in tenantRows)
                        if (tenant.ParentId is long parentId && availableTenantIds.Contains(parentId) &&
                            availableTenantIds.Add(tenant.Id)) addedTenant = true;
                } while (addedTenant);
                var availableTenants = tenantRows.Where(tenant => availableTenantIds.Contains(tenant.Id))
                    .OrderBy(tenant => tenant.Name)
                    .Select(tenant => new CurrentTenantResponse(tenant.Id, tenant.Code, tenant.Name, tenant.ParentId))
                    .ToArray();
                var activeTenant = tenantRows.SingleOrDefault(tenant => tenant.Id == scope.TenantId);

                return Results.Ok(new CurrentUserResponse(
                    session.User.Id,
                    session.User.Username,
                    session.User.RoleDefinition?.Code ?? session.User.Role.ToString(),
                    session.User.RoleDefinition?.Permissions ??
                        ApiPermissionPolicy.LegacyPermissions(session.User.Role).Order(StringComparer.Ordinal).ToArray(),
                    session.User.MustChangePassword,
                    session.User.FullName,
                    session.User.NationalId,
                    session.User.MobilePhone,
                    session.User.Province,
                    session.User.County,
                    session.User.City,
                    session.User.Address,
                    activeTenant is null
                        ? null
                        : new CurrentTenantResponse(
                            activeTenant.Id,
                            activeTenant.Code,
                            activeTenant.Name,
                            activeTenant.ParentId),
                    availableTenants,
                    session.ExpiresAt,
                    operatingUnits,
                    scope.ActiveOperatingUnitId));
            };
            api.MapGet("/auth/me", getCurrentUserAsync);
            if (isV2) api.MapGet("/users/me", getCurrentUserAsync);

            api.MapPut("/auth/profile", async (
                HttpContext http, UpdateOwnProfileRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!TryGetBearer(http, out var token)) return Results.Unauthorized();
                if (!TryValidateProfile(request.FullName, request.NationalId, request.MobilePhone,
                        request.Province, request.County, request.City, request.Address, requireFullName: true,
                        requireMobilePhone: true, out var error))
                    return Results.BadRequest(new { message = error });

                var tokenHash = ApiAuthentication.HashAccessToken(token);
                var session = await db.ApiUserSessions.Include(item => item.User)
                    .SingleOrDefaultAsync(item => item.TokenHash == tokenHash && item.RevokedAt == null &&
                        item.ExpiresAt > DateTime.UtcNow, ct);
                if (session is null || !session.User.IsActive || session.User.IsPendingReview || session.User.IsArchived) return Results.Unauthorized();

                var user = session.User;
                string? requestedMobilePhone = Normalize(request.MobilePhone);
                if (!string.Equals(requestedMobilePhone, user.MobilePhone, StringComparison.Ordinal))
                    return Results.Conflict(new
                    {
                        code = "mobile_verification_required",
                        message = "تغییر شمارهٔ همراه تا زمان پیکربندی و تأیید کد پیامکی قابل ثبت نیست."
                    });
                user.FullName = request.FullName!.Trim();
                user.NationalId = Normalize(request.NationalId);
                user.Province = Normalize(request.Province);
                if (request.County is not null) user.County = Normalize(request.County);
                user.City = Normalize(request.City);
                user.Address = Normalize(request.Address);
                user.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "auth.profile_update", $"user:{user.Id}",
                    new { userId = user.Id, personalProfileUpdated = true }, ct);
                return Results.Ok(new UserProfileResponse(user.FullName, user.NationalId,
                    user.MobilePhone!, user.Province, user.County, user.City, user.Address));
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
                if (!IsValidPassword(request.NewPassword))
                    return Results.BadRequest(new { message = PasswordPolicyMessage });

                var tokenHash = ApiAuthentication.HashAccessToken(token);
                var session = await db.ApiUserSessions.Include(item => item.User)
                    .SingleOrDefaultAsync(item => item.TokenHash == tokenHash && item.RevokedAt == null &&
                        item.ExpiresAt > DateTime.UtcNow, ct);
                if (session is null || !session.User.IsActive || session.User.IsPendingReview || session.User.IsArchived)
                    return Results.Unauthorized();
                if (!session.User.MustChangePassword &&
                    (string.IsNullOrEmpty(request.CurrentPassword) ||
                     auth.VerifyPassword(session.User, request.CurrentPassword) ==
                     Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed))
                    return Results.Unauthorized();

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                session.User.PasswordHash = auth.HashPassword(session.User, request.NewPassword!);
                session.User.MustChangePassword = false;
                session.User.UpdatedAt = DateTime.UtcNow;
                await db.ApiUserSessions.Where(item => item.UserId == session.UserId &&
                        item.Id != session.Id && item.RevokedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAt, DateTime.UtcNow), ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "auth.password_change", session.User.Username,
                    new { userId = session.UserId, otherSessionsRevoked = true, currentSessionPreserved = true }, ct);
                return Results.NoContent();
            });

            if (isV2)
                api.MapGet("/users/summary", async (
                    HttpContext http, WaterMeterDbContext db, CancellationToken ct) =>
                {
                    var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
                    if (managementScope is null)
                        return Results.StatusCode(StatusCodes.Status403Forbidden);

                    http.Response.Headers.CacheControl = "no-store";
                    var users = WithinUserManagementScope(db.ApiUsers.AsNoTracking(), managementScope);
                    var counts = await users.GroupBy(_ => 1)
                        .Select(group => new
                        {
                            Active = group.Count(user => !user.IsArchived && !user.IsPendingReview && user.IsActive),
                            Inactive = group.Count(user => !user.IsArchived && !user.IsPendingReview && !user.IsActive),
                            PendingReview = group.Count(user => !user.IsArchived && user.IsPendingReview),
                            Archived = group.Count(user => user.IsArchived)
                        })
                        .SingleOrDefaultAsync(ct);

                    int active = counts?.Active ?? 0;
                    int inactive = counts?.Inactive ?? 0;
                    int pendingReview = counts?.PendingReview ?? 0;
                    int archived = counts?.Archived ?? 0;
                    return Results.Ok(new UserSummaryResponse(
                        active, inactive, pendingReview, archived,
                        active + inactive + pendingReview + archived));
                });

            api.MapGet("/users", async (
                HttpContext http, WaterMeterDbContext db, int? limit, int? offset,
                string? search, string? role, bool? isActive, bool? pendingReview, bool? archived,
                string? archiveState,
                string[]? roles, string[]? tenantCodes, long[]? operatingUnitIds,
                string? sortBy, string? sortDirection,
                CancellationToken ct) =>
            {
                var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
                if (managementScope is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                int pageSize = limit ?? 100;
                int pageOffset = offset ?? 0;
                if (pageSize is < 1 or > 200 || pageOffset < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });
                string normalizedSort = string.IsNullOrWhiteSpace(sortBy) ? "username" : sortBy.Trim().ToLowerInvariant();
                string normalizedDirection = string.IsNullOrWhiteSpace(sortDirection) ? "asc" : sortDirection.Trim().ToLowerInvariant();
                string normalizedArchiveState = string.IsNullOrWhiteSpace(archiveState)
                    ? archived == true ? "archived" : "active"
                    : archiveState.Trim().ToLowerInvariant();
                if (roles is { Length: > 50 } || tenantCodes is { Length: > 50 } ||
                    operatingUnitIds is { Length: > 50 } || roles?.Any(value => value.Length > 64) == true ||
                    tenantCodes?.Any(value => value.Length > 64) == true ||
                    operatingUnitIds?.Any(id => id < 1) == true ||
                    normalizedSort is not ("username" or "fullname" or "name" or "nationalid" or "identitynumber" or
                        "role" or "createdat" or "isactive" or "active" or "mobilephone" or "phone" or "organization" or "organizations") ||
                    normalizedArchiveState is not ("active" or "archived" or "all") ||
                    normalizedDirection is not ("asc" or "desc"))
                    return Results.BadRequest(new { message = "فیلتر یا مرتب‌سازی کاربران نامعتبر است." });
                var usersQuery = WithinUserManagementScope(db.ApiUsers.AsNoTracking(), managementScope);
                if (normalizedArchiveState != "all")
                    usersQuery = usersQuery.Where(user => user.IsArchived == (normalizedArchiveState == "archived"));
                if (isActive is bool active) usersQuery = usersQuery.Where(user => user.IsActive == active);
                if (pendingReview is bool pending) usersQuery = usersQuery.Where(user => user.IsPendingReview == pending);
                if (!string.IsNullOrWhiteSpace(role))
                {
                    string normalizedRole = role.Trim().ToLowerInvariant();
                    usersQuery = usersQuery.Where(user => user.RoleDefinition != null && user.RoleDefinition.Code == normalizedRole);
                }
                if (roles is { Length: > 0 })
                {
                    string[] selectedRoles = roles.Select(value => value.Trim().ToLowerInvariant()).Distinct().ToArray();
                    usersQuery = usersQuery.Where(user => user.RoleDefinition != null &&
                        selectedRoles.Contains(user.RoleDefinition.Code));
                }
                if (tenantCodes is { Length: > 0 })
                {
                    string[] selectedTenants = tenantCodes.Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
                    var selectedTenantIds = await db.Tenants.AsNoTracking()
                        .Where(tenant => tenant.Status == TenantStatus.Active && selectedTenants.Contains(tenant.Code))
                        .Select(tenant => tenant.Id).ToArrayAsync(ct);
                    if (selectedTenantIds.Length != selectedTenants.Length ||
                        !managementScope.AccessScope.IsSystemAdministrator &&
                        selectedTenantIds.Any(id => !managementScope.TenantIds.Contains(id)))
                        return Results.StatusCode(StatusCodes.Status403Forbidden);
                    usersQuery = usersQuery.Where(user => user.TenantId.HasValue &&
                        selectedTenantIds.Contains(user.TenantId.Value) ||
                        user.TenantAssignments.Any(assignment => selectedTenantIds.Contains(assignment.TenantId)));
                }
                if (operatingUnitIds is { Length: > 0 })
                {
                    if (!managementScope.AccessScope.IsSystemAdministrator &&
                        operatingUnitIds.Any(id => !managementScope.OperatingUnitIds.Contains(id)))
                        return Results.StatusCode(StatusCodes.Status403Forbidden);
                    usersQuery = usersQuery.Where(user => user.OperatingUnitAssignments.Any(assignment =>
                        operatingUnitIds.Contains(assignment.OperatingUnitId)));
                }
                if (!string.IsNullOrWhiteSpace(search))
                {
                    string term = search.Trim().ToLowerInvariant();
                    usersQuery = usersQuery.Where(user => user.Username.ToLower().Contains(term) ||
                        (user.FullName != null && user.FullName.ToLower().Contains(term)) ||
                        (user.NationalId != null && user.NationalId.Contains(term)) ||
                        (user.MobilePhone != null && user.MobilePhone.Contains(term)));
                }
                int total = await usersQuery.CountAsync(ct);
                IOrderedQueryable<ApiUser> orderedUsers = (normalizedSort, normalizedDirection) switch
                {
                    ("fullname" or "name", "asc") => usersQuery.OrderBy(user => user.FullName).ThenBy(user => user.NormalizedUsername),
                    ("fullname" or "name", "desc") => usersQuery.OrderByDescending(user => user.FullName).ThenBy(user => user.NormalizedUsername),
                    ("nationalid" or "identitynumber", "asc") => usersQuery.OrderBy(user => user.NationalId).ThenBy(user => user.NormalizedUsername),
                    ("nationalid" or "identitynumber", "desc") => usersQuery.OrderByDescending(user => user.NationalId).ThenBy(user => user.NormalizedUsername),
                    ("role", "asc") => usersQuery.OrderBy(user => user.RoleDefinition == null ? "" : user.RoleDefinition.Code).ThenBy(user => user.NormalizedUsername),
                    ("role", "desc") => usersQuery.OrderByDescending(user => user.RoleDefinition == null ? "" : user.RoleDefinition.Code).ThenBy(user => user.NormalizedUsername),
                    ("mobilephone" or "phone", "asc") => usersQuery.OrderBy(user => user.MobilePhone).ThenBy(user => user.NormalizedUsername),
                    ("mobilephone" or "phone", "desc") => usersQuery.OrderByDescending(user => user.MobilePhone).ThenBy(user => user.NormalizedUsername),
                    ("organization" or "organizations", "asc") => usersQuery
                        .OrderBy(user => user.TenantAssignments.OrderBy(assignment => assignment.Tenant.Name)
                            .Select(assignment => assignment.Tenant.Name).FirstOrDefault() ?? user.Tenant!.Name)
                        .ThenBy(user => user.NormalizedUsername),
                    ("organization" or "organizations", "desc") => usersQuery
                        .OrderByDescending(user => user.TenantAssignments.OrderBy(assignment => assignment.Tenant.Name)
                            .Select(assignment => assignment.Tenant.Name).FirstOrDefault() ?? user.Tenant!.Name)
                        .ThenBy(user => user.NormalizedUsername),
                    ("createdat", "asc") => usersQuery.OrderBy(user => user.CreatedAt).ThenBy(user => user.NormalizedUsername),
                    ("createdat", "desc") => usersQuery.OrderByDescending(user => user.CreatedAt).ThenBy(user => user.NormalizedUsername),
                    ("isactive" or "active", "asc") => usersQuery.OrderBy(user => user.IsActive).ThenBy(user => user.NormalizedUsername),
                    ("isactive" or "active", "desc") => usersQuery.OrderByDescending(user => user.IsActive).ThenBy(user => user.NormalizedUsername),
                    ("username", "desc") => usersQuery.OrderByDescending(user => user.NormalizedUsername),
                    _ => usersQuery.OrderBy(user => user.NormalizedUsername)
                };
                var users = await orderedUsers
                    .AsSplitQuery()
                    .Include(user => user.OperatingUnitAssignments)
                    .ThenInclude(assignment => assignment.OperatingUnit)
                    .Include(user => user.TenantAssignments)
                    .ThenInclude(assignment => assignment.Tenant)
                    .Include(user => user.RoleDefinition)
                    .Skip(pageOffset)
                    .Take(pageSize)
                    .Select(user => new UserResponse(
                        user.Id, user.Username, user.RoleDefinition == null ? user.Role.ToString() : user.RoleDefinition.Code, user.Tenant == null ? null : user.Tenant.Code,
                        user.FullName, user.NationalId, user.MobilePhone, user.Province, user.County, user.City, user.Address,
                        user.IsActive, user.IsPendingReview, user.IsArchived, user.MustChangePassword,
                        user.CreatedAt, user.UpdatedAt, user.LastLoginAt,
                        user.TenantAssignments.Select(assignment => assignment.Tenant.Code).ToArray(),
                        user.OperatingUnitAssignments.Select(assignment => assignment.OperatingUnitId).ToArray()))
                    .ToListAsync(ct);
                http.Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (isV2) return Results.Ok(new ApiPage<UserResponse>(users, total, pageSize, pageOffset));
                return Results.Ok(users);
            });

            api.MapPost("/users", async (
                HttpContext http, CreateUserRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
                if (managementScope is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateProfile(request.FullName, request.NationalId, request.MobilePhone,
                        request.Province, request.County, request.City, request.Address, requireFullName: true,
                        requireMobilePhone: true, out var profileError))
                    return Results.BadRequest(new { message = profileError });
                if (!TryValidateUsernameAndRole(request.Username, request.Role, out var legacyRole, out var error))
                    return Results.BadRequest(new { message = error });
                var roleDefinition = await ResolveRoleDefinitionAsync(db, request.Role, legacyRole, ct);
                if (roleDefinition is null) return Results.BadRequest(new { message = "نقش کاربر معتبر نیست." });
                if (!CanAssignManagedRole(managementScope, roleDefinition))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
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
                var tenantIds = await ResolveTenantIdsAsync(db, role, request.TenantCode, request.TenantCodes, ct);
                if (tenantIds is null)
                    return Results.BadRequest(new { message = "فهرست tenantها باید فعال، یکتا و شامل tenant اصلی باشد." });
                if (!IsTenantAssignmentWithinScope(managementScope, tenantIds))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var operatingUnitIds = await ResolveOperatingUnitIdsAsync(
                    db, role, tenantIds, request.OperatingUnitIds, ct);
                if (operatingUnitIds is null)
                    return Results.BadRequest(new { message = "واحدهای بهره‌برداری باید فعال و متعلق به tenant کاربر باشند." });
                if (!IsOperatingUnitAssignmentWithinScope(managementScope, operatingUnitIds, requireAtLeastOne: true))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                var auth = http.RequestServices.GetRequiredService<ApiAuthentication>();
                string initialPassword = GenerateInitialPassword();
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
                    County = Normalize(request.County),
                    City = Normalize(request.City),
                    Address = Normalize(request.Address),
                    IsActive = request.IsActive,
                    MustChangePassword = true,
                    TenantAssignments = tenantIds.Select(assignedTenantId => new ApiUserTenant
                    {
                        TenantId = assignedTenantId
                    }).ToList(),
                    OperatingUnitAssignments = operatingUnitIds.Select(id => new ApiUserOperatingUnit
                    {
                        OperatingUnitId = id
                    }).ToList(),
                    PasswordHash = string.Empty,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                user.PasswordHash = auth.HashPassword(user, initialPassword);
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
                await db.ApiUserTenants.Where(item => item.ApiUserId == user.Id)
                    .Include(item => item.Tenant).LoadAsync(ct);
                return Results.Created(ApiResourceLocation.For(http, $"users/{user.Id}"),
                    ToResponse(user, initialPassword));
            });

            api.MapPut("/users/{id:long}", async (
                HttpContext http, long id, UpdateUserRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
                if (managementScope is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateProfile(request.FullName, request.NationalId, request.MobilePhone,
                        request.Province, request.County, request.City, request.Address, requireFullName: false,
                        requireMobilePhone: false, out var profileError))
                    return Results.BadRequest(new { message = profileError });
                if (!Enum.TryParse<ApiRole>(request.Role, true, out var requestedLegacyRole) || !Enum.IsDefined(requestedLegacyRole))
                    requestedLegacyRole = ApiRole.TenantReader;

                await using var transaction = await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable, ct);
                var user = await db.ApiUsers.Include(item => item.Tenant)
                    .Include(item => item.TenantAssignments).ThenInclude(item => item.Tenant)
                    .Include(item => item.OperatingUnitAssignments)
                    .Include(item => item.RoleDefinition)
                    .AsSplitQuery()
                    .SingleOrDefaultAsync(item => item.Id == id, ct);
                if (user is null || !IsUserWithinManagementScope(user, managementScope)) return Results.NotFound();
                var roleDefinition = await ResolveRoleDefinitionAsync(db, request.Role, requestedLegacyRole, ct);
                if (roleDefinition is null) return Results.BadRequest(new { message = "نقش کاربر معتبر نیست." });
                if (!CanAssignManagedRole(managementScope, roleDefinition))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var role = ToLegacyRole(roleDefinition.Code, requestedLegacyRole);

                long? tenantId = await ResolveTenantIdAsync(db, role, request.TenantCode, ct);
                if (role != ApiRole.SystemAdministrator && tenantId is null)
                    return Results.BadRequest(new { message = "برای نقش tenant باید کد tenant فعال و یکتا باشد." });
                if (role == ApiRole.SystemAdministrator && !string.IsNullOrWhiteSpace(request.TenantCode))
                    return Results.BadRequest(new { message = "مدیر سیستم نباید به tenant محدود شود." });
                string[]? tenantCodes = request.TenantCodes ?? (role == ApiRole.SystemAdministrator
                    ? null
                    : user.TenantAssignments.Where(item => item.Tenant.Status == TenantStatus.Active)
                        .Select(item => item.Tenant.Code).Append(request.TenantCode ?? string.Empty)
                        .Where(code => !string.IsNullOrWhiteSpace(code)).Distinct(StringComparer.Ordinal).ToArray());
                var tenantIds = await ResolveTenantIdsAsync(db, role, request.TenantCode, tenantCodes, ct);
                if (tenantIds is null)
                    return Results.BadRequest(new { message = "فهرست tenantها باید فعال، یکتا و شامل tenant اصلی باشد." });
                if (!IsTenantAssignmentWithinScope(managementScope, tenantIds))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var operatingUnitIds = await ResolveOperatingUnitIdsAsync(
                    db, role, tenantIds, request.OperatingUnitIds, ct);
                if (operatingUnitIds is null)
                    return Results.BadRequest(new { message = "واحدهای بهره‌برداری باید فعال و متعلق به tenant کاربر باشند." });
                if (!IsOperatingUnitAssignmentWithinScope(managementScope, operatingUnitIds, requireAtLeastOne: true))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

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
                if (request.County is not null) user.County = Normalize(request.County);
                if (request.City is not null) user.City = Normalize(request.City);
                if (request.Address is not null) user.Address = Normalize(request.Address);
                user.UpdatedAt = DateTime.UtcNow;
                foreach (var assignment in user.OperatingUnitAssignments.ToArray())
                    db.Entry(assignment).State = EntityState.Detached;
                user.OperatingUnitAssignments.Clear();
                await db.ApiUserOperatingUnits.Where(assignment => assignment.ApiUserId == id)
                    .ExecuteDeleteAsync(ct);
                var desiredTenantIds = tenantIds.ToHashSet();
                var removedTenantAssignments = user.TenantAssignments
                    .Where(assignment => !desiredTenantIds.Contains(assignment.TenantId)).ToArray();
                db.ApiUserTenants.RemoveRange(removedTenantAssignments);
                foreach (long assignedTenantId in desiredTenantIds.Except(
                             user.TenantAssignments.Select(assignment => assignment.TenantId)))
                    user.TenantAssignments.Add(new ApiUserTenant
                    {
                        ApiUserId = id,
                        TenantId = assignedTenantId
                    });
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
                await db.ApiUserTenants.Where(item => item.ApiUserId == user.Id)
                    .Include(item => item.Tenant).LoadAsync(ct);
                return Results.Ok(ToResponse(user));
            });

            Func<HttpContext, long, ReviewUserRequest, WaterMeterDbContext, CancellationToken, Task<IResult>> reviewUserAsync = async (
                HttpContext http, long id, ReviewUserRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
                if (managementScope is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                bool approve = string.Equals(request.Decision, "approve", StringComparison.OrdinalIgnoreCase);
                bool reject = string.Equals(request.Decision, "reject", StringComparison.OrdinalIgnoreCase);
                if (!approve && !reject)
                    return Results.BadRequest(new { message = "Decision باید approve یا reject باشد." });
                var user = await db.ApiUsers.Include(item => item.RoleDefinition).Include(item => item.Tenant)
                    .Include(item => item.TenantAssignments)
                    .Include(item => item.OperatingUnitAssignments)
                    .AsSplitQuery()
                    .SingleOrDefaultAsync(item => item.Id == id, ct);
                if (user is null || !IsUserWithinManagementScope(user, managementScope)) return Results.NotFound();
                if (!user.IsPendingReview || user.IsArchived)
                    return Results.Conflict(new { message = "این کاربر در انتظار بررسی نیست یا آرشیو شده است." });
                if (reject)
                {
                    user.IsPendingReview = false;
                    user.IsActive = false;
                    user.UpdatedAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                    await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "user.reject", user.Username,
                        new { userId = id }, ct);
                    return Results.Ok(ToResponse(user));
                }
                if (string.IsNullOrWhiteSpace(request.Role) || request.Role.Equals("admin", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { message = "برای تأیید، نقش غیرمدیر سامانه را انتخاب کنید." });
                ApiRole requestedLegacyRole = Enum.TryParse<ApiRole>(request.Role, true, out var parsedRole) &&
                    Enum.IsDefined(parsedRole) ? parsedRole : ApiRole.TenantReader;
                var roleDefinition = await ResolveRoleDefinitionAsync(db, request.Role, requestedLegacyRole, ct);
                if (roleDefinition is null) return Results.BadRequest(new { message = "نقش کاربر معتبر نیست." });
                if (!CanAssignManagedRole(managementScope, roleDefinition))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var roleValue = ToLegacyRole(roleDefinition.Code, requestedLegacyRole);
                if (roleValue == ApiRole.SystemAdministrator)
                    return Results.BadRequest(new { message = "ثبت‌نام عمومی را نمی‌توان به مدیر سامانه ارتقا داد." });
                if (!await db.Tenants.AnyAsync(tenant => tenant.Id == user.TenantId &&
                        tenant.Status == TenantStatus.Active, ct))
                    return Results.Conflict(new { message = "Tenant ثبت‌نام دیگر فعال نیست." });
                var unitIds = await ResolveOperatingUnitIdsAsync(db, roleValue, [user.TenantId!.Value],
                    request.OperatingUnitIds ?? Array.Empty<long>(), ct);
                if (unitIds is null) return Results.BadRequest(new { message = "واحدهای بهره‌برداری نامعتبرند." });
                if (!IsOperatingUnitAssignmentWithinScope(managementScope, unitIds, requireAtLeastOne: true))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                user.Role = roleValue;
                user.RoleDefinitionId = roleDefinition.Id;
                user.IsPendingReview = false;
                user.IsActive = true;
                user.UpdatedAt = DateTime.UtcNow;
                foreach (var assignment in user.OperatingUnitAssignments.ToArray())
                    db.Entry(assignment).State = EntityState.Detached;
                user.OperatingUnitAssignments.Clear();
                await db.ApiUserOperatingUnits.Where(item => item.ApiUserId == id).ExecuteDeleteAsync(ct);
                user.OperatingUnitAssignments = unitIds.Select(unitId => new ApiUserOperatingUnit
                    { ApiUserId = id, OperatingUnitId = unitId }).ToList();
                db.ApiUserOperatingUnits.AddRange(user.OperatingUnitAssignments);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "user.approve", user.Username,
                    new { userId = id, role = roleDefinition.Code, operatingUnitCount = unitIds.Length }, ct);
                return Results.Ok(ToResponse(user));
            };
            api.MapPost("/users/{id:long}/review", reviewUserAsync);
            if (isV2) api.MapPost("/users/{id:long}/reviews", reviewUserAsync);

            api.MapDelete("/users/{id:long}", (HttpContext http, long id, WaterMeterDbContext db,
                CancellationToken ct) => SetUserArchivedAsync(http, id, true, db, ct));
            api.MapPost("/users/{id:long}/restore", (HttpContext http, long id, WaterMeterDbContext db,
                CancellationToken ct) => SetUserArchivedAsync(http, id, false, db, ct));

            api.MapPost("/users/{id:long}/password", async (
                HttpContext http, long id, ChangeUserPasswordRequest request, WaterMeterDbContext db,
                CancellationToken ct) => await ResetUserPasswordAsync(http, id, request, db, ct));
        }

        // Canonical v2 soft-delete restoration: DELETE archives; PATCH changes the archive state.
        endpoints.MapPatch("/api/v2/users/{id:long}", async (
            HttpContext http, long id, SetUserArchiveStateRequest request,
            WaterMeterDbContext db, CancellationToken ct) =>
        {
            if (request.IsArchived is null)
                return Results.BadRequest(new { message = "فیلد isArchived الزامی است." });
            if (request.IsArchived.Value)
                return Results.BadRequest(new { message = "برای آرشیو از DELETE استفاده کنید." });
            return await SetUserArchivedAsync(http, id, false, db, ct);
        });
        endpoints.MapPut("/api/v2/users/{id:long}/password", async (HttpContext http, long id,
            ChangeUserPasswordRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            await ResetUserPasswordAsync(http, id, request, db, ct));
        endpoints.MapPatch("/api/v2/users/me", PatchOwnProfileAsync);

        return endpoints;
    }

    private static bool CanManageUsers(ApiAccessScope scope) => scope.HasPermission("users.manage") &&
        (scope.IsSystemAdministrator || scope.UserId is not null && scope.TenantId is not null);

    private static async Task<UserManagementScope?> ResolveUserManagementScopeAsync(
        HttpContext http, WaterMeterDbContext db, CancellationToken ct)
    {
        var accessScope = ApiAccessContext.Get(http);
        if (!CanManageUsers(accessScope)) return null;
        if (accessScope.IsSystemAdministrator)
            return new UserManagementScope(accessScope, Array.Empty<long>(), Array.Empty<long>());
        if (accessScope.TenantId is not long tenantId) return null;

        var tenants = await db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Status == TenantStatus.Active)
            .Select(tenant => new { tenant.Id, tenant.ParentId })
            .ToListAsync(ct);
        var managedTenantIds = tenants.Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.Id).ToHashSet();
        if (managedTenantIds.Count == 0) return null;
        bool expanded;
        do
        {
            expanded = false;
            foreach (var tenant in tenants)
                if (tenant.ParentId is long parentId && managedTenantIds.Contains(parentId) &&
                    managedTenantIds.Add(tenant.Id)) expanded = true;
        } while (expanded);

        var requestedUnitIds = accessScope.AllowedOperatingUnitIds ?? Array.Empty<long>();
        var managedOperatingUnitIds = requestedUnitIds.Length == 0
            ? Array.Empty<long>()
            : await db.OperatingUnits.AsNoTracking()
                .Where(unit => requestedUnitIds.Contains(unit.Id) &&
                    managedTenantIds.Contains(unit.TenantId) && !unit.IsArchived)
                .Select(unit => unit.Id)
                .ToArrayAsync(ct);
        return new UserManagementScope(accessScope, managedTenantIds.ToArray(), managedOperatingUnitIds);
    }

    private static IQueryable<ApiUser> WithinUserManagementScope(
        IQueryable<ApiUser> users, UserManagementScope scope)
    {
        if (scope.AccessScope.IsSystemAdministrator) return users;
        if (scope.TenantIds.Length == 0) return users.Where(_ => false);
        return users.Where(user => user.TenantId.HasValue && scope.TenantIds.Contains(user.TenantId.Value) &&
            !user.TenantAssignments.Any(assignment => !scope.TenantIds.Contains(assignment.TenantId)) &&
            ((user.IsPendingReview && !user.OperatingUnitAssignments.Any()) ||
             (user.OperatingUnitAssignments.Any() && !user.OperatingUnitAssignments.Any(assignment =>
                 !scope.OperatingUnitIds.Contains(assignment.OperatingUnitId)))));
    }

    private static bool IsUserWithinManagementScope(ApiUser user, UserManagementScope scope)
    {
        if (scope.AccessScope.IsSystemAdministrator) return true;
        if (user.TenantId is not long tenantId || !scope.TenantIds.Contains(tenantId) ||
            user.TenantAssignments.Any(assignment => !scope.TenantIds.Contains(assignment.TenantId)))
            return false;
        if (user.IsPendingReview && user.OperatingUnitAssignments.Count == 0) return true;
        return user.OperatingUnitAssignments.Count > 0 &&
            user.OperatingUnitAssignments.All(assignment =>
                scope.OperatingUnitIds.Contains(assignment.OperatingUnitId));
    }

    private static bool IsTenantAssignmentWithinScope(UserManagementScope scope, long[] tenantIds) =>
        scope.AccessScope.IsSystemAdministrator || tenantIds.Length > 0 &&
            tenantIds.All(scope.TenantIds.Contains);

    private static bool IsOperatingUnitAssignmentWithinScope(
        UserManagementScope scope, long[] operatingUnitIds, bool requireAtLeastOne) =>
        scope.AccessScope.IsSystemAdministrator ||
        (!requireAtLeastOne || operatingUnitIds.Length > 0) &&
        operatingUnitIds.All(scope.OperatingUnitIds.Contains);

    private static bool CanAssignManagedRole(UserManagementScope scope, RoleDefinition role) =>
        scope.AccessScope.IsSystemAdministrator ||
        !role.IsProtected && role.Code != "admin" &&
        role.Permissions.All(scope.AccessScope.HasPermission);

    private static async Task<IResult> SetUserArchivedAsync(HttpContext http, long id, bool archived,
        WaterMeterDbContext db, CancellationToken ct)
    {
        var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
        if (managementScope is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var user = await db.ApiUsers.Include(item => item.TenantAssignments)
            .Include(item => item.OperatingUnitAssignments)
            .AsSplitQuery()
            .SingleOrDefaultAsync(item => item.Id == id, ct);
        if (user is null || !IsUserWithinManagementScope(user, managementScope)) return Results.NotFound();
        if (user.IsArchived == archived) return Results.Ok(new { user.Id, user.IsArchived, user.IsActive });
        if (archived && user.IsActive && user.Role == ApiRole.SystemAdministrator &&
            await db.ApiUsers.CountAsync(item => item.IsActive && !item.IsArchived &&
                item.Role == ApiRole.SystemAdministrator, ct) <= 1)
            return Results.Conflict(new { message = "آخرین مدیر سامانه را نمی‌توان آرشیو کرد." });
        user.IsArchived = archived;
        user.UpdatedAt = DateTime.UtcNow;
        if (archived)
            await db.ApiUserSessions.Where(session => session.UserId == id && session.RevokedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(session => session.RevokedAt, DateTime.UtcNow), ct);
        await db.SaveChangesAsync(ct);
        await ApiAccessContext.AuditSensitiveOperationAsync(db, http,
            archived ? "user.archive" : "user.restore", user.Username,
            new { userId = id, user.IsArchived, user.IsActive }, ct);
        return Results.Ok(new { user.Id, user.IsArchived, user.IsActive });
    }

    private static async Task<IResult> ResetUserPasswordAsync(HttpContext http, long id,
        ChangeUserPasswordRequest request, WaterMeterDbContext db, CancellationToken ct)
    {
        var managementScope = await ResolveUserManagementScopeAsync(http, db, ct);
        if (managementScope is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!IsValidPassword(request.Password))
            return Results.BadRequest(new { message = PasswordPolicyMessage });

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var user = await db.ApiUsers.Include(item => item.TenantAssignments)
            .Include(item => item.OperatingUnitAssignments)
            .AsSplitQuery()
            .SingleOrDefaultAsync(item => item.Id == id, ct);
        if (user is null || !IsUserWithinManagementScope(user, managementScope)) return Results.NotFound();
        var auth = http.RequestServices.GetRequiredService<ApiAuthentication>();
        user.PasswordHash = auth.HashPassword(user, request.Password!);
        user.MustChangePassword = true;
        user.UpdatedAt = DateTime.UtcNow;
        await db.ApiUserSessions.Where(session => session.UserId == id && session.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(session => session.RevokedAt, DateTime.UtcNow), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "user.password_change", user.Username,
            new { userId = user.Id, sessionsRevoked = true }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> PatchOwnProfileAsync(HttpContext http,
        PatchOwnProfileRequest request, WaterMeterDbContext db, CancellationToken ct)
    {
        if (!TryGetBearer(http, out var token)) return Results.Unauthorized();
        if (request.FullName is null && request.NationalId is null && request.MobilePhone is null &&
            request.Province is null && request.County is null && request.City is null && request.Address is null)
            return Results.BadRequest(new { message = "حداقل یک فیلد برای به‌روزرسانی ارسال کنید." });

        var tokenHash = ApiAuthentication.HashAccessToken(token);
        var session = await db.ApiUserSessions.Include(item => item.User)
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash && item.RevokedAt == null &&
                item.ExpiresAt > DateTime.UtcNow, ct);
        if (session is null || !session.User.IsActive || session.User.IsPendingReview || session.User.IsArchived)
            return Results.Unauthorized();

        var user = session.User;
        string? fullName = request.FullName ?? user.FullName;
        string? nationalId = request.NationalId ?? user.NationalId;
        string? mobilePhone = request.MobilePhone ?? user.MobilePhone;
        string? province = request.Province ?? user.Province;
        string? county = request.County ?? user.County;
        string? city = request.City ?? user.City;
        string? address = request.Address ?? user.Address;
        if (!TryValidateProfile(fullName, nationalId, mobilePhone, province, county, city, address,
                requireFullName: true, requireMobilePhone: true, out var error))
            return Results.BadRequest(new { message = error });
        if (!string.Equals(Normalize(mobilePhone), user.MobilePhone, StringComparison.Ordinal))
            return Results.Conflict(new
            {
                code = "mobile_verification_required",
                message = "تغییر شمارهٔ همراه تا زمان پیکربندی و تأیید کد پیامکی قابل ثبت نیست."
            });

        user.FullName = fullName!.Trim();
        user.NationalId = Normalize(nationalId);
        user.Province = Normalize(province);
        if (request.County is not null) user.County = Normalize(county);
        user.City = Normalize(city);
        user.Address = Normalize(address);
        user.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "auth.profile_update",
            $"user:{user.Id}", new { userId = user.Id, personalProfileUpdated = true }, ct);
        return Results.Ok(new UserProfileResponse(user.FullName, user.NationalId,
            user.MobilePhone!, user.Province, user.County, user.City, user.Address));
    }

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
        role = default;
        error = null;
        if (!TryValidateUsernameAndRole(username, roleText, out role, out error)) return false;
        if (!IsValidPassword(password))
        {
            error = PasswordPolicyMessage;
            return false;
        }
        return true;
    }

    private static bool TryValidateUsernameAndRole(
        string? username, string? roleText, out ApiRole role, out string? error)
    {
        var candidate = username?.Trim();
        role = default;
        error = null;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length is < 6 or > 20 ||
            candidate.Any(character => !char.IsAsciiLetterOrDigit(character) &&
                character is not ('.' or '_' or '-' or '@' or '+')))
        {
            error = "نام کاربری باید ۶ تا ۲۰ نویسه و فقط شامل حروف/ارقام لاتین و . _ - @ + باشد.";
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
        "support" or "technician" or "manager-l1" or "manager-l2" => ApiRole.TenantOperator,
        _ => fallback == ApiRole.SystemAdministrator ? ApiRole.TenantOperator : fallback
    };

    private static bool IsValidPassword(string? password) =>
        !string.IsNullOrEmpty(password) && password.Length is >= 8 and <= 256 &&
        password.Any(char.IsLower) && password.Any(char.IsUpper) &&
        password.Any(char.IsDigit) && password.Any(character => char.IsPunctuation(character) || char.IsSymbol(character));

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

    private static async Task<long[]?> ResolveTenantIdsAsync(
        WaterMeterDbContext db, ApiRole role, string? primaryTenantCode, string[]? requestedCodes,
        CancellationToken ct)
    {
        var codes = (requestedCodes ?? (string.IsNullOrWhiteSpace(primaryTenantCode)
            ? Array.Empty<string>() : [primaryTenantCode]))
            .Where(code => !string.IsNullOrWhiteSpace(code)).Select(code => code.Trim())
            .Distinct(StringComparer.Ordinal).ToArray();
        if (role == ApiRole.SystemAdministrator)
            return codes.Length == 0 && string.IsNullOrWhiteSpace(primaryTenantCode) ? Array.Empty<long>() : null;
        if (string.IsNullOrWhiteSpace(primaryTenantCode) || codes.Length == 0 ||
            !codes.Contains(primaryTenantCode.Trim(), StringComparer.Ordinal)) return null;
        var tenants = await db.Tenants.AsNoTracking().Where(tenant => codes.Contains(tenant.Code) &&
                tenant.Status == TenantStatus.Active)
            .Select(tenant => new { tenant.Id, tenant.Code }).ToListAsync(ct);
        return tenants.Count == codes.Length && tenants.Select(tenant => tenant.Code).Distinct().Count() == codes.Length
            ? tenants.Select(tenant => tenant.Id).ToArray() : null;
    }

    private static async Task<long[]?> ResolveOperatingUnitIdsAsync(
        WaterMeterDbContext db, ApiRole role, long[]? tenantIds, long[]? requestedIds, CancellationToken ct)
    {
        var ids = (requestedIds ?? Array.Empty<long>()).Distinct().ToArray();
        if (requestedIds is not null && ids.Length != requestedIds.Length)
            return null;
        if (role == ApiRole.SystemAdministrator)
            return ids.Length == 0 ? ids : null;
        if (tenantIds is null || tenantIds.Length == 0 || ids.Any(id => id <= 0))
            return null;
        if (ids.Length == 0)
            return ids;
        var allTenants = await db.Tenants.AsNoTracking().Where(tenant => tenant.Status == TenantStatus.Active)
            .Select(tenant => new { tenant.Id, tenant.ParentId }).ToListAsync(ct);
        var accessibleTenantIds = tenantIds.ToHashSet();
        bool expanded;
        do
        {
            expanded = false;
            foreach (var tenant in allTenants)
                if (tenant.ParentId is long parentId && accessibleTenantIds.Contains(parentId) &&
                    accessibleTenantIds.Add(tenant.Id)) expanded = true;
        } while (expanded);
        var activeIds = await db.OperatingUnits.AsNoTracking()
            .Where(unit => ids.Contains(unit.Id) && accessibleTenantIds.Contains(unit.TenantId) && !unit.IsArchived)
            .Select(unit => unit.Id)
            .ToListAsync(ct);
        return activeIds.Count == ids.Length ? ids.Order().ToArray() : null;
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static bool TryValidateProfile(string? fullName, string? nationalId, string? mobilePhone,
        string? province, string? county, string? city, string? address, bool requireFullName,
        bool requireMobilePhone, out string? error)
    {
        error = null;
        if (requireFullName && string.IsNullOrWhiteSpace(fullName) || fullName?.Trim().Length > 200 ||
            requireMobilePhone && string.IsNullOrWhiteSpace(mobilePhone) || nationalId?.Length > 32 ||
            mobilePhone?.Length > 32 || province?.Length > 100 || county?.Length > 100 || city?.Length > 100 ||
            address?.Length > 1024 || !LocationEndpoints.IsValidProvinceCounty(province, county))
        {
            error = "نام الزامی است؛ طول نام حداکثر ۲۰۰، شناسهٔ ملی و تلفن همراه ۳۲، استان، شهرستان و شهر ۱۰۰ و نشانی ۱۰۲۴ نویسه است؛ شهرستان باید به استان انتخابی تعلق داشته باشد.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(mobilePhone) && mobilePhone.Any(character => !char.IsAsciiDigit(character)))
        {
            error = "شمارهٔ همراه باید فقط شامل رقم باشد.";
            return false;
        }
        return true;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static UserResponse ToResponse(ApiUser user, string? initialPassword = null) => new(
        user.Id, user.Username, user.RoleDefinition?.Code ?? user.Role.ToString(), user.Tenant?.Code,
        user.FullName, user.NationalId, user.MobilePhone, user.Province, user.County, user.City, user.Address,
        user.IsActive, user.IsPendingReview, user.IsArchived, user.MustChangePassword,
        user.CreatedAt, user.UpdatedAt, user.LastLoginAt,
        user.TenantAssignments.Select(assignment => assignment.Tenant?.Code).Where(code => code is not null)
            .Select(code => code!).OrderBy(code => code).ToArray(),
        user.OperatingUnitAssignments.Select(assignment => assignment.OperatingUnitId).ToArray(),
        initialPassword);

    private static string GenerateInitialPassword()
    {
        const string lower = "abcdefghijklmnopqrstuvwxyz";
        const string upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        const string digits = "0123456789";
        const string symbols = "!#$%&()*+,-.:=?@[]^_{}~";
        string alphabet = lower + upper + digits + symbols;
        var password = new char[32];
        password[0] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        password[1] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        password[2] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        password[3] = symbols[RandomNumberGenerator.GetInt32(symbols.Length)];
        for (int index = 4; index < password.Length; index++)
            password[index] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        for (int index = password.Length - 1; index > 0; index--)
        {
            int swapIndex = RandomNumberGenerator.GetInt32(index + 1);
            (password[index], password[swapIndex]) = (password[swapIndex], password[index]);
        }
        return new string(password);
    }

    private sealed record UserManagementScope(
        ApiAccessScope AccessScope, long[] TenantIds, long[] OperatingUnitIds);

    public sealed record CreateUserRequest(
        string? Username, string? Role, string? TenantCode, long[]? OperatingUnitIds,
        string? FullName = null, string? NationalId = null, string? MobilePhone = null,
        string? Province = null, string? City = null, string? Address = null, bool IsActive = true,
        string[]? TenantCodes = null, string? County = null);
    public sealed record UpdateUserRequest(
        string? Role, string? TenantCode, bool IsActive, long[]? OperatingUnitIds,
        string? FullName = null, string? NationalId = null, string? MobilePhone = null,
        string? Province = null, string? City = null, string? Address = null, string[]? TenantCodes = null,
        string? County = null);
    public sealed record ChangeUserPasswordRequest(string? Password);
    public sealed record SetUserArchiveStateRequest(bool? IsArchived);
    public sealed record PublicRegistrationRequest(string? Username, string? Password,
        string? FullName, string? MobilePhone, string? TenantCode);
    public sealed record ReviewUserRequest(string? Decision, string? Role, long[]? OperatingUnitIds);
    public sealed record ChangeOwnPasswordRequest(string? CurrentPassword, string? NewPassword);
    public sealed record UpdateOwnProfileRequest(string? FullName, string? NationalId,
        string? MobilePhone, string? Province, string? City, string? Address, string? County = null);
    public sealed record PatchOwnProfileRequest(string? FullName = null, string? NationalId = null,
        string? MobilePhone = null, string? Province = null, string? City = null, string? Address = null,
        string? County = null);
    private sealed record UserProfileResponse(string FullName, string? NationalId,
        string MobilePhone, string? Province, string? County, string? City, string? Address);
    private sealed record UserSummaryResponse(
        int Active, int Inactive, int PendingReview, int Archived, int Total);
    private sealed record CurrentUserResponse(
        long Id, string Username, string Role, string[] Permissions, bool MustChangePassword, string? FullName, string? NationalId,
        string? MobilePhone, string? Province, string? County, string? City, string? Address,
        CurrentTenantResponse? Tenant, IReadOnlyList<CurrentTenantResponse> AvailableTenants, DateTime ExpiresAt,
        IReadOnlyList<CurrentOperatingUnitResponse> OperatingUnits, long? ActiveOperatingUnitId);
    private sealed record CurrentTenantResponse(long Id, string Code, string Name, long? ParentId);
    private sealed record CurrentOperatingUnitResponse(long Id, string Name, long? ParentId, string TenantCode);
    private sealed record UserResponse(
        long Id, string Username, string Role, string? TenantCode, string? FullName,
        string? NationalId, string? MobilePhone, string? Province, string? County, string? City, string? Address,
        bool IsActive, bool IsPendingReview, bool IsArchived, bool MustChangePassword,
        DateTime CreatedAt, DateTime UpdatedAt, DateTime? LastLoginAt, string[] TenantCodes,
        long[] OperatingUnitIds, string? InitialPassword = null);
}
