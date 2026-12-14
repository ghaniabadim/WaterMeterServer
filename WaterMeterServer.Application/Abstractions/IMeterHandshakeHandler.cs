using WaterMeterServer.Domain.Models;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Application.Abstractions;

public interface IMeterHandshakeHandler
{
    Task<byte[]?> HandleAsync(MeterFrame frame, ConnectionContext context);
}
