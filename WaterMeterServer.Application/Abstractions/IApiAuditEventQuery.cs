using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Application.Abstractions;

public interface IApiAuditEventQuery
{
    Task<IReadOnlyList<ApiAuditEvent>> ListAsync(int pageSize, long? beforeId,
        CancellationToken cancellationToken);
}
