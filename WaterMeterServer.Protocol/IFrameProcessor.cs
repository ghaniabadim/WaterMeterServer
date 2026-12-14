using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Protocol;

/// <summary>Handles a parsed inbound frame and creates an optional protocol response.</summary>
public interface IFrameProcessor
{
    Task<byte[]?> DispatchAsync(MeterFrame frame, ConnectionContext context);
    Task<byte[]?> RetryPendingReadCommandAsync(MeterFrame frame, ConnectionContext context);
}
