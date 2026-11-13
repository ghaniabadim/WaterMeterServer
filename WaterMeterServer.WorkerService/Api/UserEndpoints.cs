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
    private const string PasswordPolicyMessage =
        "گذرواژه باید ۸ تا ۲۵۶ نویسه و شامل حرف کوچک، حرف بزرگ، عدد و نماد باشد.";

    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapPost("/auth/register", async (
                HttpContext http, PublicRegistrationRequest request, WaterMeterDbContext db,
                ApiAuthentication auth, CancellationToken ct) =>
            {
                if (!TryValidateIdentity(request.Username, request.Password, "customer", out _, out var error))
                    return Results.BadRequest(new { message = error });
                if (!TryValidateProfile(request.FullName, null, request.MobilePhone, null, null, null,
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
                return Results.Accepted($"/api/v1/users/{user.Id}", new { user.Id, status = "pendingReview" });
            }).RequireRateLimiting("api-login");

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

                return Results.Ok(new CurrentUserResponse(
                    session.User.Id,
                    session.User.Username,
                    session.User.RoleDefinition?.Code ?? session.User.Role.ToString(),
                    session.User.MustChangePassword,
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
                user.City = Normalize(request.City);
                user.Address = Normalize(request.Address);
                user.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(
                    db, http, "auth.profile_update", $"user:{user.Id}",
                    new { userId = user.Id, personalProfileUpdated = true }, ct);
                return Results.Ok(new UserProfileResponse(user.FullName, user.NationalId,
                    user.MobilePhone!, user.Province, user.City, user.Address));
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

            api.MapGet("/users", async (
                HttpContext http, WaterMeterDbContext db, int? limit, int? offset,
                string? search, string? role, bool? isActive, bool? pendingReview, bool? archived,
                CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                int pageSize = limit ?? 100;
                int pageOffset = offset ?? 0;
                if (pageSize is < 1 or > 200 || pageOffset < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });
                var usersQuery = db.ApiUsers.AsNoTracking();
                usersQuery = usersQuery.Where(user => user.IsArchived == (archived ?? false));
                if (isActive is bool active) usersQuery = usersQuery.Where(user => user.IsActive == active);
                if (pendingReview is bool pending) usersQuery = usersQuery.Where(user => user.IsPendingReview == pending);
                if (!string.IsNullOrWhiteSpace(role))
                {
                    string normalizedRole = role.Trim().ToLowerInvariant();
                    usersQuery = usersQuery.Where(user => user.RoleDefinition != null && user.RoleDefinition.Code == normalizedRole);
                }
                if (!string.IsNullOrWhiteSpace(search))
                {
                    string term = search.Trim().ToLowerInvariant();
                    usersQuery = usersQuery.Where(user => user.Username.ToLower().Contains(term) ||
                        (user.FullName != null && user.FullName.ToLower().Contains(term)) ||
                        (user.MobilePhone != null && user.MobilePhone.Contains(term)));
                }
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
                        user.IsActive, user.IsPendingReview, user.IsArchived, user.MustChangePassword,
                        user.CreatedAt, user.UpdatedAt, user.LastLoginAt,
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
                        request.Province, request.City, request.Address, requireFullName: true,
                        requireMobilePhone: true, out var profileError))
                    return Results.BadRequest(new { message = profileError });
                if (!TryValidateUsernameAndRole(request.Username, request.Role, out var legacyRole, out var error))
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
                    IsActive = request.IsActive,
                    MustChangePassword = true,
                    OperatingUnitAssignments = operatingUnitIds.Select(id => new ApiUserOperatingUnit
                    {
                        OperatingUnitId = id
                    }).ToList(),
                    PasswordHash = string.Empty,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                user.PasswordHash = auth.HashPassword(user, request.MobilePhone!.Trim());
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

            api.MapPost("/users/{id:long}/review", async (
                HttpContext http, long id, ReviewUserRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                bool approve = string.Equals(request.Decision, "approve", StringComparison.OrdinalIgnoreCase);
                bool reject = string.Equals(request.Decision, "reject", StringComparison.OrdinalIgnoreCase);
                if (!approve && !reject)
                    return Results.BadRequest(new { message = "Decision باید approve یا reject باشد." });
                var user = await db.ApiUsers.Include(item => item.RoleDefinition).Include(item => item.Tenant)
                    .Include(item => item.OperatingUnitAssignments)
                    .SingleOrDefaultAsync(item => item.Id == id, ct);
                if (user is null) return Results.NotFound();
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
                var roleValue = ToLegacyRole(roleDefinition.Code, requestedLegacyRole);
                if (roleValue == ApiRole.SystemAdministrator)
                    return Results.BadRequest(new { message = "ثبت‌نام عمومی را نمی‌توان به مدیر سامانه ارتقا داد." });
                if (!await db.Tenants.AnyAsync(tenant => tenant.Id == user.TenantId &&
                        tenant.Status == TenantStatus.Active, ct))
                    return Results.Conflict(new { message = "Tenant ثبت‌نام دیگر فعال نیست." });
                var unitIds = await ResolveOperatingUnitIdsAsync(db, roleValue, user.TenantId,
                    request.OperatingUnitIds ?? Array.Empty<long>(), ct);
                if (unitIds is null) return Results.BadRequest(new { message = "واحدهای بهره‌برداری نامعتبرند." });
                user.Role = roleValue;
                user.RoleDefinitionId = roleDefinition.Id;
                user.IsPendingReview = false;
                user.IsActive = true;
                user.UpdatedAt = DateTime.UtcNow;
                await db.ApiUserOperatingUnits.Where(item => item.ApiUserId == id).ExecuteDeleteAsync(ct);
                user.OperatingUnitAssignments = unitIds.Select(unitId => new ApiUserOperatingUnit
                    { ApiUserId = id, OperatingUnitId = unitId }).ToList();
                db.ApiUserOperatingUnits.AddRange(user.OperatingUnitAssignments);
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "user.approve", user.Username,
                    new { userId = id, role = roleDefinition.Code, operatingUnitCount = unitIds.Length }, ct);
                return Results.Ok(ToResponse(user));
            });

            api.MapDelete("/users/{id:long}", (HttpContext http, long id, WaterMeterDbContext db,
                CancellationToken ct) => SetUserArchivedAsync(http, id, true, db, ct));
            api.MapPost("/users/{id:long}/restore", (HttpContext http, long id, WaterMeterDbContext db,
                CancellationToken ct) => SetUserArchivedAsync(http, id, false, db, ct));

            api.MapPost("/users/{id:long}/password", async (
                HttpContext http, long id, ChangeUserPasswordRequest request, WaterMeterDbContext db,
                CancellationToken ct) =>
            {
                if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!IsValidPassword(request.Password))
                    return Results.BadRequest(new { message = PasswordPolicyMessage });

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var user = await db.ApiUsers.SingleOrDefaultAsync(item => item.Id == id, ct);
                if (user is null) return Results.NotFound();
                var auth = http.RequestServices.GetRequiredService<ApiAuthentication>();
                user.PasswordHash = auth.HashPassword(user, request.Password!);
                user.MustChangePassword = true;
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

    private static async Task<IResult> SetUserArchivedAsync(HttpContext http, long id, bool archived,
        WaterMeterDbContext db, CancellationToken ct)
    {
        if (!IsSystemAdministrator(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var user = await db.ApiUsers.SingleOrDefaultAsync(item => item.Id == id, ct);
        if (user is null) return Results.NotFound();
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
        if (!string.IsNullOrWhiteSpace(mobilePhone) && mobilePhone.Any(character => !char.IsAsciiDigit(character)))
        {
            error = "شمارهٔ همراه باید فقط شامل رقم باشد.";
            return false;
        }
        return true;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static UserResponse ToResponse(ApiUser user) => new(
        user.Id, user.Username, user.RoleDefinition?.Code ?? user.Role.ToString(), user.Tenant?.Code,
        user.FullName, user.NationalId, user.MobilePhone, user.Province, user.City, user.Address,
        user.IsActive, user.IsPendingReview, user.IsArchived, user.MustChangePassword,
        user.CreatedAt, user.UpdatedAt, user.LastLoginAt,
        user.OperatingUnitAssignments.Select(assignment => assignment.OperatingUnitId).ToArray());

    public sealed record CreateUserRequest(
        string? Username, string? Role, string? TenantCode, long[]? OperatingUnitIds,
        string? FullName = null, string? NationalId = null, string? MobilePhone = null,
        string? Province = null, string? City = null, string? Address = null, bool IsActive = true);
    public sealed record UpdateUserRequest(
        string? Role, string? TenantCode, bool IsActive, long[]? OperatingUnitIds,
        string? FullName = null, string? NationalId = null, string? MobilePhone = null,
        string? Province = null, string? City = null, string? Address = null);
    public sealed record ChangeUserPasswordRequest(string? Password);
    public sealed record PublicRegistrationRequest(string? Username, string? Password,
        string? FullName, string? MobilePhone, string? TenantCode);
    public sealed record ReviewUserRequest(string? Decision, string? Role, long[]? OperatingUnitIds);
    public sealed record ChangeOwnPasswordRequest(string? CurrentPassword, string? NewPassword);
    public sealed record UpdateOwnProfileRequest(string? FullName, string? NationalId,
        string? MobilePhone, string? Province, string? City, string? Address);
    private sealed record UserProfileResponse(string FullName, string? NationalId,
        string MobilePhone, string? Province, string? City, string? Address);
    private sealed record CurrentUserResponse(
        long Id, string Username, string Role, bool MustChangePassword, string? FullName, string? NationalId,
        string? MobilePhone, string? Province, string? City, string? Address,
        CurrentTenantResponse? Tenant, DateTime ExpiresAt,
        IReadOnlyList<CurrentOperatingUnitResponse> OperatingUnits, long? ActiveOperatingUnitId);
    private sealed record CurrentTenantResponse(long Id, string Code, string Name);
    private sealed record CurrentOperatingUnitResponse(long Id, string Name, long? ParentId, string TenantCode);
    private sealed record UserResponse(
        long Id, string Username, string Role, string? TenantCode, string? FullName,
        string? NationalId, string? MobilePhone, string? Province, string? City, string? Address,
        bool IsActive, bool IsPendingReview, bool IsArchived, bool MustChangePassword,
        DateTime CreatedAt, DateTime UpdatedAt, DateTime? LastLoginAt, long[] OperatingUnitIds);
}
