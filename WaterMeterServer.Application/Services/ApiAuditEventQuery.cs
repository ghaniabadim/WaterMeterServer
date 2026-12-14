using WaterMeterServer.Application.Abstractions;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Application.Services;

public sealed class ApiAuditEventQuery(IApiAuditEventReader reader) : IApiAuditEventQuery
{
    public Task<IReadOnlyList<ApiAuditEvent>> ListAsync(int pageSize, long? beforeId,
        CancellationToken cancellationToken) => reader.ListAsync(pageSize, beforeId, cancellationToken);
}
