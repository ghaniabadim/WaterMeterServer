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
    long? ActiveOperatingUnitId = null)
{
    public bool IsSystemAdministrator => Role == ApiRole.SystemAdministrator;
    public bool CanWrite => Role is ApiRole.TenantOperator or ApiRole.SystemAdministrator;
}
