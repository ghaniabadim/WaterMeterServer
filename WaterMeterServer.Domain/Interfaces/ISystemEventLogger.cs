using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Interfaces;

public interface ISystemEventLogger
{
    Task LogEventAsync(LogLevel level, string category, string message, string? exception = null);
}
