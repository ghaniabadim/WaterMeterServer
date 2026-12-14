using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WaterMeterServer.Application.Abstractions;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Application.Services;

public sealed class MeterHandshakeHandler : IMeterHandshakeHandler
{
    private readonly ILogger<MeterHandshakeHandler> _logger;
    private readonly IProtocolBuilder _protocolBuilder;
    private readonly ISessionManager _sessionManager;
    private readonly IServiceScopeFactory _scopeFactory;

    public MeterHandshakeHandler(
        ILogger<MeterHandshakeHandler> logger,
        IProtocolBuilder protocolBuilder,
        ISessionManager sessionManager,
        IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _protocolBuilder = protocolBuilder;
        _sessionManager = sessionManager;
        _scopeFactory = scopeFactory;
    }

    public async Task<byte[]?> HandleAsync(MeterFrame frame, ConnectionContext context)
    {
        _logger.LogInformation("Processing handshake for Mid: {Mid}", frame.Mid);

        if (frame.DecryptedData.Length >= 41 &&
            frame.DecryptedData[0] == 0x09 &&
            frame.DecryptedData[1] == 0x02)
        {
            int meterIdLength = frame.DecryptedData[2];
            if (meterIdLength > 0 && meterIdLength <= 34)
            {
                int meterIdBytesLength = (meterIdLength + 1) / 2;
                var meterIdBytes = frame.DecryptedData.AsSpan(3, meterIdBytesLength);
                var meterId = Utils.BcdToString(meterIdBytes).Substring(0, meterIdLength);
                frame.MeterId = meterId;

                await using var handshakeLock = await _sessionManager
                    .AcquireHandshakeLockAsync(
                        meterId,
                        context.ConnectionCancellation?.Token ?? CancellationToken.None)
                    .ConfigureAwait(false);

                // A repeated handshake on the owning live connection is a retry,
                // not a request to replace and cancel that same connection.
                if (string.Equals(context.MeterId, meterId, StringComparison.Ordinal) &&
                    context.SessionId is uint existingSessionId &&
                    _sessionManager.ValidateSession(meterId, existingSessionId))
                {
                    _logger.LogInformation(
                        "Repeated handshake acknowledged for the active connection. Meter={MeterId}, SessionId={SessionId}",
                        meterId,
                        existingSessionId);
                    return _protocolBuilder.BuildHandshakeResponse(
                        frame.Mid,
                        existingSessionId,
                        frame.DecryptedData,
                        ProtocolConstants.HandshakeSuccess);
                }

                using var scope = _scopeFactory.CreateScope();
                var deviceRegistry = scope.ServiceProvider.GetRequiredService<IDeviceRegistry>();
                var device = await deviceRegistry.GetDeviceAsync(meterId);
                if (device == null)
                {
                    _logger.LogWarning("Handshake rejected for unregistered meter: {MeterId}", meterId);
                    return _protocolBuilder.BuildHandshakeResponse(
                        frame.Mid,
                        0,
                        frame.DecryptedData,
                        ProtocolConstants.HandshakeFailure);
                }

                // Authorize before replacing the currently active connection.
                if (_sessionManager.GetSession(meterId) != null)
                {
                    _sessionManager.RemoveSession(meterId);
                    _logger.LogInformation("Previous session cleared for Meter: {MeterId}", meterId);
                }

                var sessionId = _sessionManager.GenerateSessionId(meterId);
                context.MeterId = meterId;
                context.ResetForNewSession(sessionId);
                device.LastSessionId = sessionId;
                device.LastSeenAt = Utils.DateTimeToInstant(DateTime.Now);
                await deviceRegistry.UpdateDeviceAtivityAsync(device);
                context.Device = device;
                if (context.ConnectionCancellation != null)
                {
                    _sessionManager.RegisterActiveConnection(
                        meterId,
                        sessionId,
                        context.ConnectionCancellation);
                }

                return _protocolBuilder.BuildHandshakeResponse(
                    frame.Mid,
                    sessionId,
                    frame.DecryptedData,
                    ProtocolConstants.HandshakeSuccess);
            }
        }

        return _protocolBuilder.BuildHandshakeResponse(
            frame.Mid,
            0,
            frame.DecryptedData,
            ProtocolConstants.HandshakeFailure);
    }
}
