using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;

namespace WaterMeterServer.WebApi;

public sealed class ApiAuthenticationMiddleware
{
    private readonly RequestDelegate _next;

    public ApiAuthenticationMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await _next(context);
            return;
        }

        if (HttpMethods.IsOptions(context.Request.Method) ||
            context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
        {
            await _next(context);
            return;
        }

        if (context.Request.Path.StartsWithSegments("/api/auth/login") ||
            context.Request.Path.StartsWithSegments("/api/v1/auth/login") ||
            context.Request.Path.StartsWithSegments("/api/v2/auth/login") ||
            context.Request.Path.StartsWithSegments("/api/auth/register") ||
            context.Request.Path.StartsWithSegments("/api/v1/auth/register") ||
            context.Request.Path.StartsWithSegments("/api/v2/auth/register"))
        {
            await _next(context);
            return;
        }

        ApiCredentialScope? credentialScope = null;
        bool mustChangePassword = false;
        if (context.Request.Headers.TryGetValue("Authorization", out var authorization) &&
            authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization.ToString()["Bearer ".Length..].Trim();
            var session = await context.RequestServices.GetRequiredService<IApiSessionValidator>()
                .ValidateAsync(token, context.RequestAborted);
            if (session is not null)
            {
                mustChangePassword = session.MustChangePassword;
                credentialScope = session.CredentialScope;
            }
        }
        if (credentialScope is null && context.Request.Headers.TryGetValue("X-Api-Key", out var supplied))
        {
            byte[] suppliedBytes = System.Text.Encoding.UTF8.GetBytes(supplied.ToString());
            foreach (ApiKeyOptions options in context.RequestServices
                .GetRequiredService<IReadOnlyList<ApiKeyOptions>>())
            {
                if (CryptographicOperations.FixedTimeEquals(
                    suppliedBytes,
                    System.Text.Encoding.UTF8.GetBytes(options.Value)))
                {
                    credentialScope = options.Scope;
                    break;
                }
            }
        }
        if (credentialScope is null)
        {
            if (IsSensitiveApiMutation(context))
                await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                    context,
                    context.RequestServices.GetRequiredService<SystemEventLogger>(),
                    null,
                    "authentication_required");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var isOwnAuthenticationAction =
            context.Request.Path.Value?.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase) == true ||
            context.Request.Path.Value?.EndsWith("/auth/password", StringComparison.OrdinalIgnoreCase) == true;
        var currentPath = context.Request.Path.Value ?? string.Empty;
        bool isPasswordChange = currentPath.EndsWith("/auth/password", StringComparison.OrdinalIgnoreCase);
        bool isOwnIdentityRead = currentPath.EndsWith("/auth/me", StringComparison.OrdinalIgnoreCase);
        bool isLogout = currentPath.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase);
        if (mustChangePassword && !isPasswordChange && !isOwnIdentityRead && !isLogout)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                code = "password_change_required",
                message = "برای ادامهٔ کار، ابتدا گذرواژهٔ اولیه را تغییر دهید."
            }, context.RequestAborted);
            return;
        }
        if (credentialScope.Role == WaterMeterServer.Domain.Models.ApiRole.TenantReader &&
            !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
            !isOwnAuthenticationAction && !HasMutationPermission(context, credentialScope.Permissions))
        {
            if (IsSensitiveApiMutation(context))
                await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                    context,
                    context.RequestServices.GetRequiredService<SystemEventLogger>(),
                    credentialScope,
                    "role_read_only");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        long? activeOperatingUnitId = null;
        if (context.Request.Headers.TryGetValue("X-Operating-Unit-Id", out var activeUnitHeader))
        {
            if (!long.TryParse(activeUnitHeader.ToString(), out var parsedUnitId) || parsedUnitId <= 0)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            activeOperatingUnitId = parsedUnitId;
        }

        string? selectedTenantCode = null;
        if (context.Request.Headers.TryGetValue("X-Tenant-Code", out var tenantHeader))
        {
            selectedTenantCode = tenantHeader.ToString().Trim();
            if (selectedTenantCode.Length is 0 or > 128)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
        }

        var resolvedScope = await context.RequestServices.GetRequiredService<IApiAccessResolver>().ResolveAsync(
            credentialScope, context.RequestAborted, activeOperatingUnitId, selectedTenantCode);
        if (resolvedScope is null)
        {
            if (IsSensitiveApiMutation(context))
                await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                    context,
                    context.RequestServices.GetRequiredService<SystemEventLogger>(),
                    credentialScope,
                    "tenant_unavailable");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        ApiAccessContext.Set(context, resolvedScope);
        var requestPath = context.Request.Path.Value ?? string.Empty;
        var normalizedRequestPath = requestPath.TrimEnd('/');
        bool readsOwnIdentity = requestPath.EndsWith("/auth/me", StringComparison.OrdinalIgnoreCase);
        bool readsRoleCatalog = requestPath.EndsWith("/roles", StringComparison.OrdinalIgnoreCase) ||
            requestPath.EndsWith("/permissions", StringComparison.OrdinalIgnoreCase);
        bool readsManagedUsers = resolvedScope.HasPermission("users.manage") &&
            (normalizedRequestPath.Equals("/api/users", StringComparison.OrdinalIgnoreCase) ||
             normalizedRequestPath.Equals("/api/v1/users", StringComparison.OrdinalIgnoreCase) ||
             normalizedRequestPath.Equals("/api/v2/users", StringComparison.OrdinalIgnoreCase) ||
             normalizedRequestPath.Equals("/api/v2/users/summary", StringComparison.OrdinalIgnoreCase));
        if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
            !readsOwnIdentity && !readsRoleCatalog && !readsManagedUsers &&
            !resolvedScope.HasPermission("data.read"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
            !isOwnAuthenticationAction && !HasMutationPermission(context, resolvedScope.Permissions))
        {
            if (IsSensitiveApiMutation(context))
                await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                    context,
                    context.RequestServices.GetRequiredService<SystemEventLogger>(),
                    credentialScope,
                    "permission_missing");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await _next(context);
        if (IsSensitiveApiMutation(context) &&
            context.Response.StatusCode is StatusCodes.Status400BadRequest or
                StatusCodes.Status403Forbidden or StatusCodes.Status409Conflict)
        {
            await ApiAccessContext.AuditSensitiveRequestRejectionAsync(
                context, context.RequestServices.GetRequiredService<SystemEventLogger>());
        }

    }

    private static bool IsSensitiveApiMutation(HttpContext context)
    {
        if (HttpMethods.IsOptions(context.Request.Method)) return false;
        var path = context.Request.Path.Value;
        if (path is null) return false;
        return path.Contains("/users", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/auth/register", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/auth/profile", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/auth/password", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase) ||
            (HttpMethods.IsPost(context.Request.Method) &&
             (path.EndsWith("/commands", StringComparison.OrdinalIgnoreCase) ||
              path.EndsWith("/requests", StringComparison.OrdinalIgnoreCase) ||
              path.EndsWith("/firmware", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool HasMutationPermission(HttpContext context, IReadOnlySet<string>? permissions) =>
        ApiPermissionPolicy.AllowsMutation(context.Request.Path.Value, permissions);
}
