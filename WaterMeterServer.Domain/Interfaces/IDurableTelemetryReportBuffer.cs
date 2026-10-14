using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Domain.Interfaces;

public interface IDurableTelemetryReportBuffer
{
    ValueTask PushReportAsync(DurableTelemetryReport report, CancellationToken cancellationToken = default);
    Task<DurableTelemetryReport[]> PopReportsAsync(int maxCount, CancellationToken cancellationToken);
    Task AcknowledgeAsync(DurableTelemetryReport[] reports, CancellationToken cancellationToken);
}
