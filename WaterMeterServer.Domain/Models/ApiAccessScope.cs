namespace WaterMeterServer.Domain.Models;

public enum ApiRole
{
    TenantReader,
    TenantOperator,
    SystemAdministrator
}

/// <summary>The resolved authorization scope for one API request.</summary>
public sealed record ApiAccessScope(
    ApiRole Role,
    long? TenantId,
    long? UserId = null,
    long[]? AllowedOperatingUnitIds = null,
    long? ActiveOperatingUnitId = null,
    string? RoleCode = null,
    IReadOnlySet<string>? Permissions = null)
{
    public bool IsSystemAdministrator => Role == ApiRole.SystemAdministrator;
    public bool CanWrite => HasPermission("data.write") || Role is ApiRole.TenantOperator or ApiRole.SystemAdministrator;
    public bool HasPermission(string permission) =>
        Permissions?.Contains(permission, StringComparer.OrdinalIgnoreCase) == true ||
        (permission == "data.read" && Enum.IsDefined(Role)) ||
        (permission == "data.write" && Role is ApiRole.TenantOperator or ApiRole.SystemAdministrator) ||
        (permission == "users.manage" && Role == ApiRole.SystemAdministrator) ||
        (permission == "roles.manage" && Role == ApiRole.SystemAdministrator);
}
