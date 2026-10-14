using System.Net;
using System.Net.Sockets;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Infrastructure.Stores;
using WaterMeterServer.Networking;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class TcpServerConnectionTests
{
    private const string AesKey = "676F6C64636172643030323530323533";
    private const string HandshakeHex = "680500003A01017EDFFC051800D1BA253D8199ABB21EDC11CD2B2D8E03FBB8F45B7815CA66C7077E28404F0B9FA99503CEE6EE31696BDAE34416";

    [Fact]
    public async Task TcpServer_NewHandshakeForSameMeter_ReplacesPreviousConnection()
    {
        var port = GetFreePort();
        var sessions = new SessionManager();
        var registry = new HandshakeDeviceRegistry();
        using var services = new ServiceCollection()
            .AddSingleton<IDeviceRegistry>(registry)
            .BuildServiceProvider();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(new AesCryptoService(AesKey)),
            sessions,
            telemetryBuffer: null!,
            services.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
        var server = new TcpServer(
            port,
            new FrameParser(new AesCryptoService(AesKey)),
            dispatcher,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            systemEventLogger: null!,
            sessions,
            maxConnections: 4,
            idleTimeout: TimeSpan.FromSeconds(10),
            readBufferBytes: 4096);
        using var shutdown = new CancellationTokenSource();
        var serverTask = server.StartAsync(shutdown.Token);
        using var first = await ConnectAsync(port);

        await first.GetStream().WriteAsync(Convert.FromHexString(HandshakeHex));
        var firstResponse = await ReadFrameAsync(first.GetStream(), TimeSpan.FromSeconds(3));
        var parsedFirstResponse = ParseFrame(firstResponse);
        Assert.Equal((byte)0x02, parsedFirstResponse.ControlCode);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(parsedFirstResponse.DecryptedData.AsSpan(20, 2)));
        var meterId = registry.LastMeterId;
        Assert.False(string.IsNullOrWhiteSpace(meterId));
        var oldSession = Assert.IsType<uint>(sessions.GetSession(meterId!));

        using var second = await ConnectAsync(port);
        await second.GetStream().WriteAsync(Convert.FromHexString(HandshakeHex));
        var secondResponse = await ReadFrameAsync(second.GetStream(), TimeSpan.FromSeconds(3));
        var parsedSecondResponse = ParseFrame(secondResponse);
        Assert.Equal((byte)0x02, parsedSecondResponse.ControlCode);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(parsedSecondResponse.DecryptedData.AsSpan(20, 2)));
        var newSession = Assert.IsType<uint>(sessions.GetSession(meterId!));

        Assert.NotEqual(oldSession, newSession);
        Assert.False(sessions.ValidateSession(meterId!, oldSession));
        Assert.True(sessions.ValidateSession(meterId!, newSession));
        Assert.True(await IsClosedAsync(first.GetStream(), TimeSpan.FromSeconds(3)));
        using (var secondReadTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await second.GetStream().ReadExactlyAsync(new byte[1], secondReadTimeout.Token));
        }

        shutdown.Cancel();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task TcpServer_ConcurrentHandshakesForSameMeter_LeaveOnlyNewestSessionActive()
    {
        var port = GetFreePort();
        var sessions = new SessionManager();
        var observedSessions = new ObservingSessionManager(sessions);
        var registry = new GatedHandshakeDeviceRegistry();
        using var services = new ServiceCollection()
            .AddSingleton<IDeviceRegistry>(registry)
            .BuildServiceProvider();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(new AesCryptoService(AesKey)),
            observedSessions,
            telemetryBuffer: null!,
            services.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
        var server = new TcpServer(
            port,
            new FrameParser(new AesCryptoService(AesKey)),
            dispatcher,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            systemEventLogger: null!,
            observedSessions,
            maxConnections: 4,
            idleTimeout: TimeSpan.FromSeconds(10),
            readBufferBytes: 4096);
        using var shutdown = new CancellationTokenSource();
        var serverTask = server.StartAsync(shutdown.Token);
        using var first = await ConnectAsync(port);
        using var second = await ConnectAsync(port);

        try
        {
            var handshake = Convert.FromHexString(HandshakeHex);
            await first.GetStream().WriteAsync(handshake);
            await registry.FirstLookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            // Hold the first handshake inside the per-meter lock while the second arrives.
            await second.GetStream().WriteAsync(handshake);
            await observedSessions.SecondHandshakeLockRequested.Task.WaitAsync(TimeSpan.FromSeconds(3));
            registry.ReleaseFirstLookup();

            var secondResponse = ParseFrame(await ReadFrameAsync(second.GetStream(), TimeSpan.FromSeconds(3)));
            Assert.Equal((byte)0x02, secondResponse.ControlCode);
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(secondResponse.DecryptedData.AsSpan(20, 2)));

            var meterId = registry.LastMeterId;
            Assert.False(string.IsNullOrWhiteSpace(meterId));
            var activeSession = Assert.IsType<uint>(sessions.GetSession(meterId!));
            Assert.True(sessions.ValidateSession(meterId!, activeSession));
            Assert.True(await DrainsAndClosesAsync(first.GetStream(), TimeSpan.FromSeconds(3)));
            using var secondReadTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await second.GetStream().ReadExactlyAsync(new byte[1], secondReadTimeout.Token));
        }
        finally
        {
            registry.ReleaseFirstLookup();
            shutdown.Cancel();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task TcpServer_HandlesFragmentedHandshakeAndCoalescedRetryOnSameConnection()
    {
        var port = GetFreePort();
        var sessions = new SessionManager();
        var registry = new HandshakeDeviceRegistry();
        using var services = new ServiceCollection()
            .AddSingleton<IDeviceRegistry>(registry)
            .BuildServiceProvider();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(new AesCryptoService(AesKey)),
            sessions,
            telemetryBuffer: null!,
            services.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
        var server = new TcpServer(
            port,
            new FrameParser(new AesCryptoService(AesKey)),
            dispatcher,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            systemEventLogger: null!,
            sessions,
            maxConnections: 2,
            idleTimeout: TimeSpan.FromSeconds(5),
            readBufferBytes: 4096);
        using var shutdown = new CancellationTokenSource();
        var serverTask = server.StartAsync(shutdown.Token);
        using var client = await ConnectAsync(port);

        try
        {
            var handshake = Convert.FromHexString(HandshakeHex);
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(handshake.AsMemory(0, 3));
            await Task.Delay(TimeSpan.FromMilliseconds(50));

            // Finish the first handshake and append its retry in one socket write.
            var coalesced = new byte[handshake.Length - 3 + handshake.Length];
            handshake.AsSpan(3).CopyTo(coalesced);
            handshake.CopyTo(coalesced, handshake.Length - 3);
            await stream.WriteAsync(coalesced);

            var firstResponse = ParseFrame(await ReadFrameAsync(stream, TimeSpan.FromSeconds(3)));
            var firstSession = BinaryPrimitives.ReadUInt32BigEndian(firstResponse.DecryptedData.AsSpan(22, 4));
            Assert.NotEqual(0u, firstSession);

            var retryResponse = ParseFrame(await ReadFrameAsync(stream, TimeSpan.FromSeconds(3)));
            var retrySession = BinaryPrimitives.ReadUInt32BigEndian(retryResponse.DecryptedData.AsSpan(22, 4));
            var meterId = registry.LastMeterId;

            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(retryResponse.DecryptedData.AsSpan(20, 2)));
            Assert.Equal(firstSession, retrySession);
            Assert.Equal(firstSession, sessions.GetSession(meterId!));
            using var readTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await client.GetStream().ReadExactlyAsync(new byte[1], readTimeout.Token));
        }
        finally
        {
            shutdown.Cancel();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task TcpServer_HandshakeForUnknownMeter_ReturnsFailureWithoutCreatingSession()
    {
        var port = GetFreePort();
        var sessions = new SessionManager();
        var registry = new HandshakeDeviceRegistry(deviceExists: false);
        using var services = new ServiceCollection()
            .AddSingleton<IDeviceRegistry>(registry)
            .BuildServiceProvider();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(new AesCryptoService(AesKey)),
            sessions,
            telemetryBuffer: null!,
            services.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
        var server = new TcpServer(
            port,
            new FrameParser(new AesCryptoService(AesKey)),
            dispatcher,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            systemEventLogger: null!,
            sessions,
            maxConnections: 2,
            idleTimeout: TimeSpan.FromSeconds(5),
            readBufferBytes: 4096);
        using var shutdown = new CancellationTokenSource();
        var serverTask = server.StartAsync(shutdown.Token);
        using var client = await ConnectAsync(port);

        await client.GetStream().WriteAsync(Convert.FromHexString(HandshakeHex));
        var response = ParseFrame(await ReadFrameAsync(client.GetStream(), TimeSpan.FromSeconds(3)));
        var meterId = registry.LastMeterId;

        Assert.NotNull(meterId);
        Assert.Equal((byte)0x02, response.ControlCode);
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(response.DecryptedData.AsSpan(20, 2)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(response.DecryptedData.AsSpan(22, 4)));
        Assert.Null(sessions.GetSession(meterId!));

        shutdown.Cancel();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task TcpServer_RejectsConnectionsOverConfiguredLimit()
    {
        var port = GetFreePort();
        using var shutdown = new CancellationTokenSource();
        var server = CreateServer(port, maxConnections: 1, idleTimeout: TimeSpan.FromSeconds(5));
        var serverTask = server.StartAsync(shutdown.Token);
        using var first = await ConnectAsync(port);
        using var second = await ConnectAsync(port);

        Assert.True(await IsClosedAsync(second.GetStream(), TimeSpan.FromSeconds(3)));

        using var firstReadTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await first.GetStream().ReadExactlyAsync(new byte[1], firstReadTimeout.Token));

        shutdown.Cancel();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task TcpServer_ClosesConnectionAfterConfiguredIdleTimeout()
    {
        var port = GetFreePort();
        using var shutdown = new CancellationTokenSource();
        var server = CreateServer(port, maxConnections: 2, idleTimeout: TimeSpan.FromMilliseconds(300));
        var serverTask = server.StartAsync(shutdown.Token);
        using var client = await ConnectAsync(port);

        Assert.True(await IsClosedAsync(client.GetStream(), TimeSpan.FromSeconds(3)));

        shutdown.Cancel();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task TcpServer_ClientDisconnectsMidFrame_ShutdownCompletesWithoutHanging()
    {
        var port = GetFreePort();
        using var shutdown = new CancellationTokenSource();
        var server = CreateServer(port, maxConnections: 2, idleTimeout: TimeSpan.FromSeconds(5));
        var serverTask = server.StartAsync(shutdown.Token);
        using (var client = await ConnectAsync(port))
        {
            await client.GetStream().WriteAsync(Convert.FromHexString(HandshakeHex).AsMemory(0, 8));
            client.Client.Shutdown(SocketShutdown.Send);
        }

        shutdown.Cancel();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void TcpServer_RejectsInputBufferTooSmallForMaximumFrameAndReadChunk()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => new TcpServer(
            port: 0,
            new FrameParser(new AesCryptoService(AesKey), maximumFrameLength: 4096),
            dispatcher: null!,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            systemEventLogger: null!,
            new SessionManager(),
            maxConnections: 1,
            idleTimeout: TimeSpan.FromSeconds(1),
            readBufferBytes: 4096,
            maxBufferedBytes: 8191));

        Assert.Equal("maxBufferedBytes", exception.ParamName);
    }

    private static TcpServer CreateServer(int port, int maxConnections, TimeSpan idleTimeout)
    {
        var sessionManager = new SessionManager();
        return new TcpServer(
            port,
            new FrameParser(new AesCryptoService(AesKey)),
            dispatcher: null!,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            systemEventLogger: null!,
            sessionManager,
            maxConnections,
            idleTimeout,
            readBufferBytes: 4096);
    }

    private static MeterFrame ParseFrame(byte[] bytes)
    {
        var sequence = new ReadOnlySequence<byte>(bytes);
        var parser = new FrameParser(new AesCryptoService(AesKey));
        Assert.True(parser.TryParse(ref sequence, out var frame, out _));
        return Assert.IsType<MeterFrame>(frame);
    }

    private static async Task<byte[]> ReadFrameAsync(NetworkStream stream, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        var header = new byte[5];
        await stream.ReadExactlyAsync(header, cancellation.Token);
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(3, 2));
        var frame = new byte[length];
        header.CopyTo(frame, 0);
        await stream.ReadExactlyAsync(frame.AsMemory(header.Length), cancellation.Token);
        return frame;
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(TimeSpan.FromSeconds(3));
        return client;
    }

    private static async Task<bool> IsClosedAsync(NetworkStream stream, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await stream.ReadExactlyAsync(new byte[1], cancellation.Token);
            return false;
        }
        catch (EndOfStreamException)
        {
            return true;
        }
    }

    private static async Task<bool> DrainsAndClosesAsync(NetworkStream stream, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        var buffer = new byte[256];
        try
        {
            while (await stream.ReadAsync(buffer, cancellation.Token) != 0)
            {
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed class HandshakeDeviceRegistry : IDeviceRegistry
    {
        private readonly bool _deviceExists;

        public HandshakeDeviceRegistry(bool deviceExists = true) => _deviceExists = deviceExists;

        public string? LastMeterId { get; private set; }

        public Task<Device?> GetDeviceAsync(string meterId)
        {
            LastMeterId = meterId;
            return Task.FromResult<Device?>(_deviceExists ? new Device
            {
                Id = 1,
                SerialNumber = meterId,
                Status = (short)DeviceStatus.Active
            } : null);
        }

        public Task UpdateDeviceAtivityAsync(Device device) => Task.CompletedTask;
    }

    private sealed class GatedHandshakeDeviceRegistry : IDeviceRegistry
    {
        private readonly TaskCompletionSource _firstLookupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFirstLookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _lookupCount;

        public TaskCompletionSource FirstLookupStarted => _firstLookupStarted;
        public string? LastMeterId { get; private set; }

        public async Task<Device?> GetDeviceAsync(string meterId)
        {
            LastMeterId = meterId;
            if (Interlocked.Increment(ref _lookupCount) == 1)
            {
                _firstLookupStarted.TrySetResult();
                await _releaseFirstLookup.Task;
            }

            return new Device
            {
                Id = 1,
                SerialNumber = meterId,
                Status = (short)DeviceStatus.Active
            };
        }

        public Task UpdateDeviceAtivityAsync(Device device) => Task.CompletedTask;

        public void ReleaseFirstLookup() => _releaseFirstLookup.TrySetResult();
    }

    private sealed class ObservingSessionManager : ISessionManager
    {
        private readonly ISessionManager _inner;
        private int _lockRequestCount;

        public ObservingSessionManager(ISessionManager inner) => _inner = inner;

        public TaskCompletionSource SecondHandshakeLockRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<IAsyncDisposable> AcquireHandshakeLockAsync(string meterSerialNumber, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _lockRequestCount) == 2)
                SecondHandshakeLockRequested.TrySetResult();
            return _inner.AcquireHandshakeLockAsync(meterSerialNumber, cancellationToken);
        }

        public void RegisterActiveConnection(string meterSerialNumber, uint sessionId, CancellationTokenSource cancellation) => _inner.RegisterActiveConnection(meterSerialNumber, sessionId, cancellation);
        public void UnregisterActiveConnection(string meterSerialNumber, uint sessionId, CancellationTokenSource cancellation) => _inner.UnregisterActiveConnection(meterSerialNumber, sessionId, cancellation);
        public uint GenerateSessionId(string meterSerialNumber) => _inner.GenerateSessionId(meterSerialNumber);
        public bool ValidateSession(string meterId, uint sessionId) => _inner.ValidateSession(meterId, sessionId);
        public bool ValidateSessionAndSequence(string meterId, uint sessionId, byte incomingMid) => _inner.ValidateSessionAndSequence(meterId, sessionId, incomingMid);
        public void RemoveSession(string meterId) => _inner.RemoveSession(meterId);
        public uint? GetSession(string meterId) => _inner.GetSession(meterId);
        public string? GetMeterIdBySession(uint sessionId) => _inner.GetMeterIdBySession(sessionId);
    }
}
