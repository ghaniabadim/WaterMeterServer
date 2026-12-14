using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Interfaces;

public interface ICommunicationLogQueue
{
    ValueTask WriteAsync(CommunicationLog log, CancellationToken cancellationToken = default);
}
