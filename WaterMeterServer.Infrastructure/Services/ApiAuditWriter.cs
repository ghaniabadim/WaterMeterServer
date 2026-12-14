using System.Text.Json;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Services;

public sealed class ApiAuditWriter(WaterMeterDbContext db) : IApiAuditWriter
{
    public async Task WriteSensitiveOperationAsync(
        ApiAccessScope scope,
        string action,
        string meter,
        object outcome,
        string? clientIp,
        string traceId,
        CancellationToken cancellationToken)
    {
        db.SystemEventLogs.Add(new SystemEventLog
        {
            Level = WaterMeterServer.Domain.Entities.LogLevel.Info,
            Category = "ApiAudit",
            Message = JsonSerializer.Serialize(new
            {
                action,
                meter,
                outcome,
                role = scope.Role.ToString(),
                tenantId = scope.TenantId,
                clientIp,
                traceId
            }),
            Timestamp = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
