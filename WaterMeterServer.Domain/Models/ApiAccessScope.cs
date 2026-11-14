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
    IReadOnlySet<string>? Permissions = null,
    long[]? ActiveOperatingUnitIds = null)
{
    public bool IsSystemAdministrator => Role == ApiRole.SystemAdministrator;
    public long[]? EffectiveOperatingUnitIds => ActiveOperatingUnitIds ??
        (ActiveOperatingUnitId is long activeId ? [activeId] : null);
    public bool CanWrite => HasPermission("data.write") ||
        (RoleCode is null && Role is ApiRole.TenantOperator or ApiRole.SystemAdministrator);
    public bool HasPermission(string permission) =>
        Permissions?.Contains(permission, StringComparer.OrdinalIgnoreCase) == true ||
        (RoleCode is null && permission == "data.read" && Enum.IsDefined(Role)) ||
        (RoleCode is null && permission == "data.write" && Role is ApiRole.TenantOperator or ApiRole.SystemAdministrator) ||
        (RoleCode is null && permission is "users.manage" or "roles.manage" && Role == ApiRole.SystemAdministrator) ||
        (RoleCode is null && Role == ApiRole.SystemAdministrator && permission is "meters.manage" or "subscribers.manage" or
            "operating-units.manage" or "commands.read" or "commands.write" or "firmware.manage" or "audit.read");
}
