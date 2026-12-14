namespace WaterMeterServer.Domain.Models;

/// <summary>The validated identity claims supplied by an API credential.</summary>
public sealed record ApiCredentialScope(ApiRole Role, string? TenantCode, long? UserId = null,
    string? RoleCode = null, IReadOnlySet<string>? Permissions = null)
{
    public static ApiCredentialScope Create(ApiRole role, string? tenantCode, long? userId = null,
        string? roleCode = null, IReadOnlySet<string>? permissions = null)
    {
        if (permissions is null && string.IsNullOrWhiteSpace(roleCode))
            permissions = ApiPermissionPolicy.LegacyPermissions(role);
        var scope = new ApiCredentialScope(
            role,
            string.IsNullOrWhiteSpace(tenantCode) ? null : tenantCode.Trim(),
            userId, roleCode, permissions);
        scope.Validate();
        return scope;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Role))
            throw new ArgumentException("API role is not supported.");
        if (Role != ApiRole.SystemAdministrator && string.IsNullOrWhiteSpace(TenantCode))
            throw new ArgumentException("Tenant-scoped API roles require a tenant code.");
        if (TenantCode?.Length > 128)
            throw new ArgumentException("Tenant code cannot exceed 128 characters.");
        if (UserId is <= 0)
            throw new ArgumentException("API user id must be positive.");
    }
}
