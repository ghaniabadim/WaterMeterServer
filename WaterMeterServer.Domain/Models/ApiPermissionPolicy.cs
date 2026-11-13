namespace WaterMeterServer.Domain.Models;

/// <summary>Maps API mutation routes to catalog permissions while retaining the legacy data.write grant.</summary>
public static class ApiPermissionPolicy
{
    public static IReadOnlySet<string> LegacyPermissions(ApiRole role) => role switch
    {
        ApiRole.TenantReader => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "data.read" },
        ApiRole.TenantOperator => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "data.read", "data.write" },
        ApiRole.SystemAdministrator => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "data.read", "data.write", "users.manage", "roles.manage", "meters.manage",
            "subscribers.manage", "operating-units.manage", "commands.read", "commands.write",
            "firmware.manage", "audit.read"
        },
        _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    };

    public static bool AllowsMutation(string? path, IReadOnlySet<string>? permissions)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        bool Has(string permission) => permissions?.Contains(permission, StringComparer.OrdinalIgnoreCase) == true;

        if (path.Contains("/auth/", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.Contains("/commands", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/requests", StringComparison.OrdinalIgnoreCase))
            return Has("data.write") || Has("commands.read") || Has("commands.write");
        if (path.EndsWith("/firmware", StringComparison.OrdinalIgnoreCase))
            return Has("data.write") || Has("firmware.manage");

        string? resourcePermission = path.Contains("/users", StringComparison.OrdinalIgnoreCase) ? "users.manage" :
            path.Contains("/roles", StringComparison.OrdinalIgnoreCase) ? "roles.manage" :
            path.Contains("/meters", StringComparison.OrdinalIgnoreCase) ? "meters.manage" :
            path.Contains("/subscribers", StringComparison.OrdinalIgnoreCase) ? "subscribers.manage" :
            path.Contains("/operating-units", StringComparison.OrdinalIgnoreCase) ? "operating-units.manage" : null;
        return Has("data.write") || resourcePermission is not null && Has(resourcePermission);
    }
}
