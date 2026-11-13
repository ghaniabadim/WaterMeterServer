using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Infrastructure.Tests;

public sealed class ApiAccessScopePermissionTests
{
    [Fact]
    public void Legacy_read_only_role_cannot_write()
    {
        var scope = new ApiAccessScope(ApiRole.TenantReader, 12);

        Assert.True(scope.HasPermission("data.read"));
        Assert.False(scope.HasPermission("data.write"));
        Assert.False(scope.HasPermission("users.manage"));
        Assert.False(scope.CanWrite);
    }

    [Fact]
    public void Catalog_permissions_extend_legacy_read_only_role_without_granting_unlisted_access()
    {
        var scope = new ApiAccessScope(
            ApiRole.TenantReader,
            12,
            Permissions: new HashSet<string>(["data.read", "data.write"], StringComparer.OrdinalIgnoreCase));

        Assert.True(scope.CanWrite);
        Assert.True(scope.HasPermission("data.write"));
        Assert.False(scope.HasPermission("users.manage"));
        Assert.False(scope.HasPermission("arbitrary.permission"));
    }

    [Fact]
    public void Legacy_system_administrator_retains_existing_permissions()
    {
        var scope = new ApiAccessScope(ApiRole.SystemAdministrator, null);

        Assert.True(scope.IsSystemAdministrator);
        Assert.True(scope.HasPermission("roles.manage"));
        Assert.True(scope.HasPermission("users.manage"));
        Assert.True(scope.CanWrite);
    }

    [Fact]
    public void Read_command_permission_does_not_allow_write_or_firmware()
    {
        var scope = new ApiAccessScope(
            ApiRole.TenantReader,
            12,
            Permissions: new HashSet<string>(["data.read", "commands.read"], StringComparer.OrdinalIgnoreCase));

        Assert.True(scope.HasPermission("commands.read"));
        Assert.False(scope.HasPermission("commands.write"));
        Assert.False(scope.HasPermission("firmware.manage"));
    }

    [Fact]
    public void Assigned_role_with_empty_permissions_is_fail_closed()
    {
        var scope = new ApiAccessScope(
            ApiRole.TenantReader,
            12,
            RoleCode: "customer",
            Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.False(scope.HasPermission("data.read"));
        Assert.False(scope.HasPermission("data.write"));
        Assert.False(scope.CanWrite);
    }

    [Fact]
    public void Resource_permissions_only_allow_mutations_for_their_resource()
    {
        IReadOnlySet<string> permissions = new HashSet<string>(["meters.manage"], StringComparer.OrdinalIgnoreCase);

        Assert.True(ApiPermissionPolicy.AllowsMutation("/api/v1/meters/123", permissions));
        Assert.False(ApiPermissionPolicy.AllowsMutation("/api/v1/subscribers", permissions));
        Assert.False(ApiPermissionPolicy.AllowsMutation("/api/v1/operating-units", permissions));
    }

    [Fact]
    public void Resource_manager_can_write_without_the_legacy_global_write_grant()
    {
        var scope = new ApiAccessScope(
            ApiRole.TenantReader,
            12,
            RoleCode: "subscriber-manager",
            Permissions: new HashSet<string>(["subscribers.manage"], StringComparer.OrdinalIgnoreCase));

        Assert.False(scope.CanWrite);
        Assert.True(scope.HasPermission("subscribers.manage"));
        Assert.True(ApiPermissionPolicy.AllowsMutation("/api/v1/subscribers/42", scope.Permissions));
        Assert.False(ApiPermissionPolicy.AllowsMutation("/api/v1/meters/serial", scope.Permissions));
    }

    [Fact]
    public void Legacy_data_write_remains_backward_compatible()
    {
        IReadOnlySet<string> permissions = new HashSet<string>(["data.write"], StringComparer.OrdinalIgnoreCase);

        Assert.True(ApiPermissionPolicy.AllowsMutation("/api/v1/meters/123", permissions));
        Assert.True(ApiPermissionPolicy.AllowsMutation("/api/v1/subscribers", permissions));
        Assert.True(ApiPermissionPolicy.AllowsMutation("/api/v1/operating-units", permissions));
    }

    [Fact]
    public void Command_and_firmware_permissions_are_separate()
    {
        IReadOnlySet<string> permissions = new HashSet<string>(["commands.read"], StringComparer.OrdinalIgnoreCase);

        Assert.True(ApiPermissionPolicy.AllowsMutation("/api/v1/meters/123/requests", permissions));
        Assert.False(ApiPermissionPolicy.AllowsMutation("/api/v1/meters/123/firmware", permissions));
    }
}
