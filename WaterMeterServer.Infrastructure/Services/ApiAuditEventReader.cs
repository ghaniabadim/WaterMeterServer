using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Services;

public sealed class ApiAuditEventReader(WaterMeterDbContext db) : IApiAuditEventReader
{
    public async Task<IReadOnlyList<ApiAuditEvent>> ListAsync(int pageSize, long? beforeId,
        CancellationToken cancellationToken) =>
        await db.SystemEventLogs.AsNoTracking()
            .Where(entry => entry.Category == "ApiAudit" &&
                (beforeId == null || entry.Id < beforeId.Value))
            .OrderByDescending(entry => entry.Id)
            .Take(pageSize)
            .Select(entry => new ApiAuditEvent(entry.Id, entry.Level, entry.Message, entry.Timestamp))
            .ToListAsync(cancellationToken);
}
