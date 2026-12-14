using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Domain.Interfaces;

public interface IApiSessionValidator
{
    Task<ApiSessionIdentity?> ValidateAsync(string token, CancellationToken cancellationToken);
}
