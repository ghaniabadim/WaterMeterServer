using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Domain.Interfaces;

public interface IApiAuditWriter
{
    Task WriteSensitiveOperationAsync(
        ApiAccessScope scope,
        string action,
        string meter,
        object outcome,
        string? clientIp,
        string traceId,
        CancellationToken cancellationToken);
}
