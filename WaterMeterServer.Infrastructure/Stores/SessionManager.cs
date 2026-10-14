using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.Infrastructure.Stores
{
    public class SessionManager : ISessionManager
    {
        private readonly ConcurrentDictionary<string, uint> _activeSessions = new();
        private readonly ConcurrentDictionary<uint, string> _sessionToMeterMap = new();
        private readonly ConcurrentDictionary<string, byte> _lastMids = new();
        private readonly ConcurrentDictionary<string, DateTimeOffset> _lastActivity = new();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _handshakeLocks = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, (uint SessionId, CancellationTokenSource Cancellation)> _activeConnections = new(StringComparer.Ordinal);
        private readonly object _sessionMutationLock = new();
        private readonly TimeSpan _sessionTtl;
        private readonly Func<DateTimeOffset> _now;

        public SessionManager(TimeSpan? sessionTtl = null, Func<DateTimeOffset>? now = null)
        {
            _sessionTtl = sessionTtl ?? TimeSpan.FromMinutes(30);
            if (_sessionTtl <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(sessionTtl));
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        public async ValueTask<IAsyncDisposable> AcquireHandshakeLockAsync(
            string meterSerialNumber,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(meterSerialNumber);
            var semaphore = _handshakeLocks.GetOrAdd(
                meterSerialNumber,
                static _ => new SemaphoreSlim(1, 1));

            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new SemaphoreLease(semaphore);
        }

        public uint GenerateSessionId(string meterSerialNumber)
        {
            CancellationTokenSource? previousConnection;
            uint sessionId;
            lock (_sessionMutationLock)
            {
                previousConnection = RemoveSessionCore(meterSerialNumber);

                uint sid;
                do
                {
                    sid = (uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(
                        0x10000000,
                        int.MaxValue);
                }
                while (!_sessionToMeterMap.TryAdd(sid, meterSerialNumber));

                _activeSessions[meterSerialNumber] = sid;
                _lastActivity[meterSerialNumber] = _now();
                sessionId = sid;
            }

            previousConnection?.Cancel();
            return sessionId;
        }

        public void RegisterActiveConnection(
            string meterSerialNumber,
            uint sessionId,
            CancellationTokenSource cancellation)
        {
            CancellationTokenSource? previousConnection = null;
            var sessionIsCurrent = true;
            lock (_sessionMutationLock)
            {
                if (!_activeSessions.TryGetValue(meterSerialNumber, out var activeSessionId) ||
                    activeSessionId != sessionId)
                {
                    sessionIsCurrent = false;
                }
                else if (_activeConnections.TryGetValue(meterSerialNumber, out var current) &&
                         current.SessionId == sessionId &&
                         ReferenceEquals(current.Cancellation, cancellation))
                {
                    return;
                }
                else
                {
                    if (_activeConnections.TryGetValue(meterSerialNumber, out current))
                        previousConnection = current.Cancellation;

                    _activeConnections[meterSerialNumber] = (sessionId, cancellation);
                }
            }

            if (!sessionIsCurrent)
            {
                cancellation.Cancel();
                return;
            }

            if (!ReferenceEquals(previousConnection, cancellation))
                previousConnection?.Cancel();
        }

        public void UnregisterActiveConnection(
            string meterSerialNumber,
            uint sessionId,
            CancellationTokenSource cancellation)
        {
            CancellationTokenSource? detachedConnection = null;
            lock (_sessionMutationLock)
            {
                if (_activeSessions.TryGetValue(meterSerialNumber, out var activeSessionId) &&
                    activeSessionId == sessionId &&
                    _activeConnections.TryGetValue(meterSerialNumber, out var current) &&
                    current.SessionId == sessionId &&
                    ReferenceEquals(current.Cancellation, cancellation))
                {
                    _activeConnections.TryRemove(meterSerialNumber, out _);
                    detachedConnection = RemoveSessionCore(meterSerialNumber);
                }
            }

            detachedConnection?.Cancel();
        }

        public bool ValidateSession(string meterId, uint sessionId)
        {
            if (!_activeSessions.TryGetValue(meterId, out var activeSid) || activeSid != sessionId)
                return false;

            if (!_lastActivity.TryGetValue(meterId, out var lastActivity) ||
                _now() - lastActivity > _sessionTtl)
            {
                RemoveSession(meterId);
                return false;
            }

            _lastActivity[meterId] = _now();
            return true;
        }

        public bool ValidateSessionAndSequence(string meterId, uint sessionId, byte incomingMid)
        {
            // ۱. بررسی SessionId
            if (!ValidateSession(meterId, sessionId)) return false;

            // ۲. بررسی توالی MID (باید مقدار قبلی + 1 باشد)
            if (_lastMids.TryGetValue(meterId, out var lastMid))
            {
                byte expectedMid = (byte)((lastMid + 1) % 256);
                if (incomingMid != expectedMid) return false;
            }

            _lastMids[meterId] = incomingMid;
            return true;
        }

        public void RemoveSession(string meterId)
        {
            CancellationTokenSource? connection;
            lock (_sessionMutationLock)
            {
                connection = RemoveSessionCore(meterId);
            }

            connection?.Cancel();
        }

        private CancellationTokenSource? RemoveSessionCore(string meterId)
        {
            _activeConnections.TryRemove(meterId, out var activeConnection);
            if (_activeSessions.TryRemove(meterId, out var sid))
            {
                _sessionToMeterMap.TryRemove(sid, out _);
                _lastMids.TryRemove(meterId, out _);
                _lastActivity.TryRemove(meterId, out _);
            }

            return activeConnection.Cancellation;
        }

        private sealed class SemaphoreLease(SemaphoreSlim semaphore) : IAsyncDisposable
        {
            private SemaphoreSlim? _semaphore = semaphore;

            public ValueTask DisposeAsync()
            {
                Interlocked.Exchange(ref _semaphore, null)?.Release();
                return ValueTask.CompletedTask;
            }
        }

        public uint? GetSession(string meterId)
        {
            return _activeSessions.TryGetValue(meterId, out var sessionId) &&
                   ValidateSession(meterId, sessionId)
                ? sessionId
                : null;
        }

        public string? GetMeterIdBySession(uint sessionId)
        {
            // حل خطای CS0161 با پیاده‌سازی مسیر بازگشت
            return _sessionToMeterMap.TryGetValue(sessionId, out var meterId) ? meterId : null;
        }
    }
}
