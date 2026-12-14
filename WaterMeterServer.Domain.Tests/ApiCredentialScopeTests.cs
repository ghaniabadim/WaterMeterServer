using WaterMeterServer.Domain.Models;
using WaterMeterServer.Domain.Security;

namespace WaterMeterServer.Domain.Tests;

public sealed class ApiCredentialScopeTests
{
    [Fact]
    public void CreateNormalizesTenantAndPreservesAssignedPermissions()
    {
        var permissions = new HashSet<string>(["meters.manage"], StringComparer.OrdinalIgnoreCase);
        var scope = ApiCredentialScope.Create(ApiRole.TenantOperator, " tenant-a ", 12, "meter-admin", permissions);

        Assert.Equal("tenant-a", scope.TenantCode);
        Assert.Equal(12, scope.UserId);
        Assert.Equal("meter-admin", scope.RoleCode);
        Assert.Same(permissions, scope.Permissions);
    }

    [Fact]
    public void CreateRejectsTenantScopedCredentialWithoutTenant()
    {
        Assert.Throws<ArgumentException>(() => ApiCredentialScope.Create(ApiRole.TenantReader, null));
    }

    [Fact]
    public void CreateRejectsInvalidUserId()
    {
        Assert.Throws<ArgumentException>(() => ApiCredentialScope.Create(ApiRole.SystemAdministrator, null, 0));
    }

    [Fact]
    public void TokenHashRemainsUppercaseSha256Hex()
    {
        Assert.Equal(
            "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD",
            ApiTokenHash.Compute("abc"));
    }
}
