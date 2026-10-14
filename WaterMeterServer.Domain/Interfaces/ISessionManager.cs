namespace WaterMeterServer.Domain.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    public interface ISessionManager
    {
        ValueTask<IAsyncDisposable> AcquireHandshakeLockAsync(
            string meterSerialNumber,
            CancellationToken cancellationToken = default);
        void RegisterActiveConnection(string meterSerialNumber, uint sessionId, CancellationTokenSource cancellation);
        void UnregisterActiveConnection(string meterSerialNumber, uint sessionId, CancellationTokenSource cancellation);
        uint GenerateSessionId(string meterSerialNumber);
        bool ValidateSession(string meterId, uint sessionId);

        bool ValidateSessionAndSequence(string meterId, uint sessionId, byte incomingMid);

        void RemoveSession(string meterId);
        uint? GetSession(string meterId);

        string? GetMeterIdBySession(uint sessionId);
    }
}
