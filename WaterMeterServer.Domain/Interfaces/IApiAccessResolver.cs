using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Domain.Interfaces;

public interface IApiAccessResolver
{
    Task<ApiAccessScope?> ResolveAsync(
        ApiCredentialScope credentialScope,
        CancellationToken cancellationToken,
        long? activeOperatingUnitId = null,
        string? requestedTenantCode = null);
}
