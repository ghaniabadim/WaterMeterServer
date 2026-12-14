using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WebApi;

public static class LoginEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/auth/login", HandleLoginAsync).RequireRateLimiting("api-login");
        endpoints.MapPost("/api/v1/auth/login", HandleLoginAsync).RequireRateLimiting("api-login");
        endpoints.MapPost("/api/v2/auth/login", HandleLoginAsync).RequireRateLimiting("api-login");
        return endpoints;
    }

    private static string GetBootstrapRoleCode(WaterMeterServer.Domain.Models.ApiRole role) => role switch
    {
        WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator => "admin",
        WaterMeterServer.Domain.Models.ApiRole.TenantOperator => "technician",
        WaterMeterServer.Domain.Models.ApiRole.TenantReader => "customer",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static string? NormalizeLoginDigits(string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var normalized = new char[value.Length];
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (character is >= '\u06F0' and <= '\u06F9')
                normalized[index] = (char)('0' + character - '\u06F0');
            else if (character is >= '\u0660' and <= '\u0669')
                normalized[index] = (char)('0' + character - '\u0660');
            else if (char.IsAsciiDigit(character))
                normalized[index] = character;
            else
                return null;
        }
        return new string(normalized);
    }

    private static async Task<IResult> HandleLoginAsync(
        LoginRequest request,
        ApiAuthentication authentication,
        IApiAccessResolver accessResolver,
        HttpContext context,
        WaterMeterDbContext db,
        SystemEventLogger eventLogger)
    {
        string identifier = request.Identifier?.Trim() is { Length: > 0 } suppliedIdentifier
            ? suppliedIdentifier
            : request.Username?.Trim() ?? string.Empty;
        string password = request.Password ?? string.Empty;
        if (identifier.Length == 0 || password.Length == 0)
        {
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context, eventLogger, "denied", scope: null);
            return Results.Unauthorized();
        }

        var normalizedUsername = ApiAuthentication.NormalizeUsername(identifier);
        var normalizedDigits = NormalizeLoginDigits(identifier);
        var matchingUsers = await db.ApiUsers
            .Where(item => item.NormalizedUsername == normalizedUsername ||
                (normalizedDigits != null &&
                    (item.NationalId == normalizedDigits || item.MobilePhone == normalizedDigits)))
            .Take(2)
            .ToListAsync(context.RequestAborted);
        var user = matchingUsers.Count == 1 ? matchingUsers[0] : null;
        if (user is not null)
        {
            await db.Entry(user).Reference(item => item.Tenant).LoadAsync(context.RequestAborted);
            await db.Entry(user).Reference(item => item.RoleDefinition).LoadAsync(context.RequestAborted);
        }

        if (matchingUsers.Count == 0 && authentication.ValidateBootstrapCredentials(identifier, password))
        {
            ApiAccessScope? bootstrapScope = null;
            if (authentication.BootstrapScope.Role == WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator)
                bootstrapScope = new ApiAccessScope(authentication.BootstrapScope.Role, null);
            else
                bootstrapScope = await accessResolver.ResolveAsync(
                    authentication.BootstrapScope, context.RequestAborted);

            if (bootstrapScope is not null)
            {
                var bootstrapRoleDefinition = await db.RoleDefinitions.SingleOrDefaultAsync(
                    role => role.Code == GetBootstrapRoleCode(authentication.BootstrapScope.Role),
                    context.RequestAborted);
                user = new WaterMeterServer.Domain.Entities.ApiUser
                {
                    Username = identifier,
                    NormalizedUsername = normalizedUsername,
                    PasswordHash = string.Empty,
                    Role = bootstrapScope.Role,
                    RoleDefinitionId = bootstrapRoleDefinition?.Id,
                    RoleDefinition = bootstrapRoleDefinition,
                    TenantId = bootstrapScope.TenantId,
                    Tenant = bootstrapScope.TenantId is long tenantId
                        ? await db.Tenants.SingleOrDefaultAsync(
                            tenant => tenant.Id == tenantId, context.RequestAborted)
                        : null,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                user.PasswordHash = authentication.HashPassword(user, password);
                db.ApiUsers.Add(user);
                try
                {
                    await db.SaveChangesAsync(context.RequestAborted);
                }
                catch (DbUpdateException exception) when (
                    exception.InnerException is PostgresException
                    {
                        SqlState: PostgresErrorCodes.UniqueViolation
                    })
                {
                    db.Entry(user).State = EntityState.Detached;
                    user = await db.ApiUsers.Include(item => item.Tenant)
                        .SingleOrDefaultAsync(item => item.NormalizedUsername == normalizedUsername,
                            context.RequestAborted);
                }
            }
        }

        if (user is not null && user.RoleDefinitionId is null &&
            authentication.ValidateBootstrapCredentials(identifier, password))
        {
            var bootstrapRoleDefinition = await db.RoleDefinitions.SingleOrDefaultAsync(
                role => role.Code == GetBootstrapRoleCode(authentication.BootstrapScope.Role),
                context.RequestAborted);
            if (bootstrapRoleDefinition is not null)
            {
                user.RoleDefinitionId = bootstrapRoleDefinition.Id;
                user.RoleDefinition = bootstrapRoleDefinition;
            }
        }

        if (matchingUsers.Count > 1 || user is null || !user.IsActive || user.IsPendingReview || user.IsArchived)
        {
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context, eventLogger, "denied", scope: null);
            return Results.Unauthorized();
        }

        var verification = authentication.VerifyPassword(user, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context, eventLogger, "denied", scope: null);
            return Results.Unauthorized();
        }

        ApiCredentialScope userCredential;
        try
        {
            userCredential = ApiCredentialScope.Create(user.Role, user.Tenant?.Code, user.Id);
        }
        catch (ArgumentException)
        {
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context, eventLogger, "denied", scope: null);
            return Results.Unauthorized();
        }
        var resolvedUserScope = await accessResolver.ResolveAsync(userCredential, context.RequestAborted);
        if (resolvedUserScope is null)
        {
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context, eventLogger, "denied", scope: null);
            return Results.Unauthorized();
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = authentication.HashPassword(user, password);
        user.LastLoginAt = DateTime.UtcNow;
        user.UpdatedAt = DateTime.UtcNow;
        var issued = authentication.CreateAccessToken();
        db.ApiUserSessions.Add(new WaterMeterServer.Domain.Entities.ApiUserSession
        {
            UserId = user.Id,
            TokenHash = ApiAuthentication.HashAccessToken(issued.Token),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = issued.ExpiresAt.UtcDateTime
        });
        await db.SaveChangesAsync(context.RequestAborted);
        var response = new LoginResponse(
            issued.Token, issued.ExpiresAt, user.RoleDefinition?.Code ?? user.Role.ToString(),
            user.Role == WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator ? null : user.Tenant?.Code,
            user.MustChangePassword);
        await ApiAccessContext.AuditAuthenticationEventAsync(
            context,
            eventLogger,
            "succeeded",
            new ApiCredentialScope(user.Role, response.TenantCode));
        return Results.Ok(response);
    }

}
