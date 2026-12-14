using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Domain.Interfaces;

public interface IApiAuditEventReader
{
    Task<IReadOnlyList<ApiAuditEvent>> ListAsync(int pageSize, long? beforeId,
        CancellationToken cancellationToken);
}
