using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Application.Services;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Stores;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Protocol;
using System.Buffers;
using System.Buffers.Binary;

namespace WaterMeterServer.Protocol.Tests;

public sealed class RemoteProtocolPhase1Tests
{
    private const string AesKey = "676F6C64636172643030323530323533";

    [Fact]
    public void FrameParser_ParsesOfficialRemoteHandshakeRequestVector()
    {
        var parser = new FrameParser(
            new WaterMeterServer.Infrastructure.Security.AesCryptoService(AesKey));
        byte[] raw = Convert.FromHexString(
            "680500003A01017EDFFC051800D1BA253D8199ABB21EDC11CD2B2D8E03FBB8F45B7815CA66C7077E28404F0B9FA99503CEE6EE31696BDAE34416");
        var buffer = new ReadOnlySequence<byte>(raw);

        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal((byte)0x05, frame!.Type);
        Assert.Equal((byte)0x01, frame.ControlCode);
        Assert.Equal(
            "09020C0000000000010000000000000000000000010001010007290002605301000201050000000600",
            Convert.ToHexString(frame.DecryptedData));
    }

    [Fact]
    public void RemoteCatalog_ContainsOnlyCurrentRemoteElectromagneticObjects()
    {
        Assert.Contains(RemoteDataObjectCatalog.Current, x => x.Id == 0x70F2);
        Assert.Contains(RemoteDataObjectCatalog.Current, x => x.Id == 0xB05C);
        Assert.Contains(RemoteDataObjectCatalog.Current, x => x.Id == 0xB070);
        Assert.Contains(RemoteDataObjectCatalog.Current, x => x.Id == 0x70EE);
        Assert.Contains(RemoteDataObjectCatalog.Current, x => x.Id == 0x430C);

        Assert.DoesNotContain(
            RemoteDataObjectCatalog.Current,
            x => x.Name.Contains("Local", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RemoteDataObjectRules_AcceptsAllDocumented70DAValues(byte value)
    {
        Assert.True(RemoteDataObjectRules.IsValidWritePayload(0x70DA, [value], out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(255)]
    public void RemoteDataObjectRules_RejectsUndocumented70DAValues(byte value)
    {
        Assert.False(RemoteDataObjectRules.IsValidWritePayload(0x70DA, [value], out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void RemoteDataObjectRules_Rejects70DAPayloadWithWrongLength()
    {
        Assert.False(RemoteDataObjectRules.IsValidWritePayload(0x70DA, [0, 1], out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void CommandObjectCatalog_EnforcesModeObjectAndPayloadForEverySubmissionPath()
    {
        Assert.True(CommandObjectCatalog.Validate(0x04, 0x70F2, [], out _));
        Assert.True(CommandObjectCatalog.Validate(0x05, 0x70DA, [2], out _));
        Assert.True(CommandObjectCatalog.Validate(0x05, 0xB055, [60], out _));
        Assert.True(CommandObjectCatalog.Validate(0x07, 0xB06B, new byte[7], out _));

        Assert.False(CommandObjectCatalog.Validate(0x04, 0x9999, [], out var unknownError));
        Assert.NotNull(unknownError);
        Assert.False(CommandObjectCatalog.Validate(0x05, 0x70F2, [1], out var readOnlyError));
        Assert.NotNull(readOnlyError);
        Assert.False(CommandObjectCatalog.Validate(0x05, 0x70DA, [3], out var rangeError));
        Assert.NotNull(rangeError);
        Assert.False(CommandObjectCatalog.Validate(0x05, 0xB055, [45], out var intervalError));
        Assert.NotNull(intervalError);
        Assert.False(CommandObjectCatalog.Validate(0x08, 0xB06B, [1, 2], out var lengthError));
        Assert.NotNull(lengthError);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(120)]
    public void RemoteDataObjectRules_AcceptsDocumentedB055Intervals(byte interval)
    {
        Assert.True(RemoteDataObjectRules.IsValidWritePayload(0xB055, [interval], out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData(0, 10, true)]
    [InlineData(0, 11, false)]
    [InlineData(1, 0, false)]
    public void RemoteDataObjectRules_Validates200ERangeAndLength(byte high, byte low, bool valid)
    {
        Assert.Equal(valid, RemoteDataObjectRules.IsValidWritePayload(0x200E, [high, low], out _));
    }

    [Fact]
    public void SessionManager_Reconnect_InvalidatesPreviousSession()
    {
        var sessions = new SessionManager();
        const string meterId = "1234567890";

        uint first = sessions.GenerateSessionId(meterId);
        sessions.RemoveSession(meterId);
        uint second = sessions.GenerateSessionId(meterId);

        Assert.NotEqual(first, second);
        Assert.False(sessions.ValidateSession(meterId, first));
        Assert.True(sessions.ValidateSession(meterId, second));
        Assert.Null(sessions.GetMeterIdBySession(first));
        Assert.Equal(meterId, sessions.GetMeterIdBySession(second));
    }

    [Fact]
    public async Task FrameDispatcher_RejectsTransportFrameFromReplacedSession()
    {
        const string meterId = "1234567890";
        var sessions = new SessionManager();
        var previousSession = sessions.GenerateSessionId(meterId);
        var context = new ConnectionContext { MeterId = meterId };
        context.ResetForNewSession(previousSession);
        var currentSession = sessions.GenerateSessionId(meterId);
        using var services = new ServiceCollection().BuildServiceProvider();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(new AesCryptoService(AesKey)),
            sessions,
            telemetryBuffer: null!,
            services.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
        var staleFrame = new MeterFrame(
            ProtocolConstants.TypeTransport,
            version: 0,
            length: 0,
            mid: 1,
            control: ProtocolConstants.ControlReporting,
            decryptedData: [])
        {
            SessionId = previousSession,
            FrameNo = 1
        };

        var response = await dispatcher.DispatchAsync(staleFrame, context);

        Assert.NotNull(response);
        Assert.False(sessions.ValidateSession(meterId, previousSession));
        Assert.True(sessions.ValidateSession(meterId, currentSession));
        var parsedResponse = ParseSingleFrame(response!);
        Assert.Equal(ProtocolConstants.ControlEndFrame, parsedResponse.ControlCode);
        Assert.Equal((byte)0x01, parsedResponse.DecryptedData[6]);
    }

    [Fact]
    public async Task FrameDispatcher_ReplaysCachedResponseForDuplicateTransportFrame()
    {
        const string meterId = "1234567890";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(meterId);
        var context = new ConnectionContext { MeterId = meterId, CurrentState = ConnectionContext.TransportState.EndConnection };
        context.ResetForNewSession(sessionId);
        context.CurrentState = ConnectionContext.TransportState.EndConnection;
        var dispatcher = CreateDispatcher(sessions);
        var frame = CreateTransportFrame(sessionId, mid: 1, frameNo: 1);

        var firstResponse = await dispatcher.DispatchAsync(frame, context);
        var duplicateResponse = await dispatcher.DispatchAsync(frame, context);

        Assert.NotNull(firstResponse);
        Assert.Equal(firstResponse, duplicateResponse);
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(ParseSingleFrame(firstResponse!).DecryptedData.AsSpan(4, 2)));
    }

    [Fact]
    public async Task FrameDispatcher_RejectsTransportFrameWithRegressedMidOrFrameNumber()
    {
        const string meterId = "1234567890";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(meterId);
        var context = new ConnectionContext { MeterId = meterId, CurrentState = ConnectionContext.TransportState.EndConnection };
        context.ResetForNewSession(sessionId);
        context.CurrentState = ConnectionContext.TransportState.EndConnection;
        var dispatcher = CreateDispatcher(sessions);

        var firstResponse = await dispatcher.DispatchAsync(CreateTransportFrame(sessionId, mid: 5, frameNo: 10), context);
        var regressedFrame = await dispatcher.DispatchAsync(CreateTransportFrame(sessionId, mid: 5, frameNo: 9), context);

        Assert.NotNull(firstResponse);
        Assert.NotNull(regressedFrame);
        Assert.Equal((byte)5, ParseSingleFrame(firstResponse!).Mid);
        Assert.Equal((byte)0x00, ParseSingleFrame(firstResponse!).DecryptedData[6]);
        Assert.Equal((byte)0x01, ParseSingleFrame(regressedFrame!).DecryptedData[6]);
        var skippedMidResponse = await dispatcher.DispatchAsync(CreateTransportFrame(sessionId, mid: 7, frameNo: 11), context);
        Assert.NotNull(skippedMidResponse);
        Assert.Equal((byte)7, ParseSingleFrame(skippedMidResponse!).Mid);
        Assert.Equal((byte)0x01, ParseSingleFrame(skippedMidResponse!).DecryptedData[6]);
    }

    [Fact]
    public async Task FrameDispatcher_TruncatedCommandResponseKeepsWaitingForResponse()
    {
        var sessions = new SessionManager();
        const string meterId = "1234567890";
        var sid = sessions.GenerateSessionId(meterId);
        var context = new ConnectionContext { MeterId = meterId, Device = new Device { Id = 42 } };
        context.ResetForNewSession(sid);
        context.CurrentState = ConnectionContext.TransportState.SendingCommand;
        context.SequenceNumber = 7;
        var dispatcher = CreateDispatcher(sessions);

        var response = await dispatcher.DispatchAsync(CreateTransportFrame(sid, 1, 1), context);

        Assert.Null(response);
        Assert.Equal(ConnectionContext.TransportState.SendingCommand, context.CurrentState);
        Assert.Equal((ushort)7, context.SequenceNumber);
        Assert.Equal((ushort)0, context.ServerFrameNumber);
    }

    [Theory]
    [InlineData(ProtocolConstants.ControlDistribution)]
    [InlineData(ProtocolConstants.ControlEndFrame)]
    public async Task FrameDispatcher_RejectsServerToTerminalControlCodesFromMeter(byte controlCode)
    {
        var sessions = new SessionManager();
        const string meterId = "1234567890";
        var sessionId = sessions.GenerateSessionId(meterId);
        var context = new ConnectionContext { MeterId = meterId, Device = new Device { Id = 42 } };
        context.ResetForNewSession(sessionId);
        var dispatcher = CreateDispatcher(sessions);
        var frame = new MeterFrame(
            ProtocolConstants.TypeTransport,
            version: 0,
            length: 0,
            mid: 1,
            control: controlCode,
            decryptedData: new byte[35])
        {
            SessionId = sessionId,
            FrameNo = 1
        };

        var response = await dispatcher.DispatchAsync(frame, context);

        Assert.NotNull(response);
        var parsed = ParseSingleFrame(response!);
        Assert.Equal(ProtocolConstants.ControlEndFrame, parsed.ControlCode);
        Assert.Equal((byte)0x01, parsed.DecryptedData[6]);
        Assert.Equal(ConnectionContext.TransportState.WaitForReporting, context.CurrentState);
        Assert.Null(context.LastTerminalMid);
        Assert.Null(context.LastTerminalFrameNumber);
        Assert.Equal((ushort)1, context.ServerFrameNumber);
    }

    private static FrameDispatcher CreateDispatcher(ISessionManager sessions)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        return new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(new AesCryptoService(AesKey)),
            sessions,
            telemetryBuffer: null!,
            services.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
    }

    private static MeterFrame CreateTransportFrame(uint sessionId, byte mid, ushort frameNo) => new(
        ProtocolConstants.TypeTransport,
        version: 0,
        length: 0,
        mid,
        control: ProtocolConstants.ControlReporting,
        decryptedData: new byte[11])
    {
        SessionId = sessionId,
        FrameNo = frameNo
    };

    private static MeterFrame ParseSingleFrame(byte[] raw)
    {
        var parser = new FrameParser(new AesCryptoService(AesKey));
        var buffer = new ReadOnlySequence<byte>(raw);
        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        return Assert.IsType<MeterFrame>(frame);
    }

    [Fact]
    public void SessionManager_ConcurrentHandshakesLeaveOneConsistentActiveSession()
    {
        var sessions = new SessionManager();
        const string meterId = "1234567890";
        var sessionIds = new System.Collections.Concurrent.ConcurrentBag<uint>();

        Parallel.For(0, 64, _ => sessionIds.Add(sessions.GenerateSessionId(meterId)));

        uint activeSession = Assert.IsType<uint>(sessions.GetSession(meterId));
        Assert.Contains(activeSession, sessionIds);
        Assert.True(sessions.ValidateSession(meterId, activeSession));
        Assert.Equal(meterId, sessions.GetMeterIdBySession(activeSession));
        Assert.Single(sessionIds, id => sessions.ValidateSession(meterId, id));
    }

    [Fact]
    public async Task SessionManager_SingletonHandshakeLockSerializesPerMeter()
    {
        var sessions = new SessionManager();
        await using var first = await sessions.AcquireHandshakeLockAsync("meter-1");
        Assert.Equal(1, sessions.HandshakeLockEntryCount);

        var secondHandshake = sessions.AcquireHandshakeLockAsync("meter-1").AsTask();
        await using var otherMeter = await sessions.AcquireHandshakeLockAsync("meter-2");
        Assert.Equal(2, sessions.HandshakeLockEntryCount);

        Assert.False(secondHandshake.IsCompleted);
        await first.DisposeAsync();
        await using var second = await secondHandshake;
    }

    [Fact]
    public async Task SessionManager_ReleasesHandshakeLocksAfterLastWaiterLeaves()
    {
        var sessions = new SessionManager();

        for (var index = 0; index < 1000; index++)
        {
            await using var handshake = await sessions.AcquireHandshakeLockAsync($"meter-{index}");
        }

        Assert.Equal(0, sessions.HandshakeLockEntryCount);
    }

    [Fact]
    public void SessionManager_ReplacingSessionCancelsOldConnectionAndIgnoresStaleCleanup()
    {
        var sessions = new SessionManager();
        const string meterId = "1234567890";
        using var oldConnection = new CancellationTokenSource();
        using var newConnection = new CancellationTokenSource();

        uint oldSession = sessions.GenerateSessionId(meterId);
        sessions.RegisterActiveConnection(meterId, oldSession, oldConnection);
        uint newSession = sessions.GenerateSessionId(meterId);
        sessions.RegisterActiveConnection(meterId, newSession, newConnection);

        Assert.True(oldConnection.IsCancellationRequested);
        Assert.True(sessions.ValidateSession(meterId, newSession));

        sessions.UnregisterActiveConnection(meterId, oldSession, oldConnection);

        Assert.True(sessions.ValidateSession(meterId, newSession));
        Assert.False(newConnection.IsCancellationRequested);

        sessions.UnregisterActiveConnection(meterId, newSession, newConnection);
        Assert.False(sessions.ValidateSession(meterId, newSession));
    }

    [Fact]
    public void SessionManager_ExpiresInactiveSessionAfterTtl()
    {
        var now = DateTimeOffset.UtcNow;
        var sessions = new SessionManager(
            TimeSpan.FromMinutes(5),
            () => now);
        uint sessionId = sessions.GenerateSessionId("1234567890");

        now = now.AddMinutes(6);

        Assert.False(sessions.ValidateSession("1234567890", sessionId));
        Assert.Null(sessions.GetSession("1234567890"));
        Assert.Null(sessions.GetMeterIdBySession(sessionId));
    }

    [Fact]
    public void ConnectionContext_AcceptsDuplicateAsReplayAndRejectsRollback()
    {
        var context = new ConnectionContext();

        Assert.Equal(
            TerminalFrameDisposition.New,
            context.AcceptTerminalFrame(mid: 1, frameNumber: 10));
        Assert.Equal(
            TerminalFrameDisposition.Duplicate,
            context.AcceptTerminalFrame(mid: 1, frameNumber: 10));
        Assert.Equal(
            TerminalFrameDisposition.Invalid,
            context.AcceptTerminalFrame(mid: 1, frameNumber: 9));
    }

    [Fact]
    public void ConnectionContext_NextMidWrapsFrom255To0()
    {
        var context = new ConnectionContext();

        Assert.Equal(TerminalFrameDisposition.New, context.AcceptTerminalFrame(mid: 255, frameNumber: 1));
        Assert.Equal(TerminalFrameDisposition.New, context.AcceptTerminalFrame(mid: 0, frameNumber: 2));
        Assert.Equal(TerminalFrameDisposition.Duplicate, context.AcceptTerminalFrame(mid: 0, frameNumber: 2));
        Assert.Equal(TerminalFrameDisposition.Invalid, context.AcceptTerminalFrame(mid: 2, frameNumber: 3));
    }

    [Fact]
    public void ConnectionContext_ResetForNewSessionClearsSequenceAndReplayState()
    {
        var context = new ConnectionContext();
        Assert.Equal(TerminalFrameDisposition.New, context.AcceptTerminalFrame(4, 10));
        Assert.Equal((ushort)1, context.NextServerFrameNumber());
        context.LastResponse = [1, 2, 3];
        context.SequenceNumber = 42;

        context.ResetForNewSession(123);

        Assert.Equal((uint)123, context.SessionId);
        Assert.Equal((ushort)0, context.SequenceNumber);
        Assert.Equal((ushort)1, context.NextServerFrameNumber());
        Assert.Null(context.LastResponse);
        Assert.Equal(TerminalFrameDisposition.New, context.AcceptTerminalFrame(1, 1));
    }

    [Fact]
    public void NegativeResponses_UseProtocolNegativeMarkers()
    {
        var builder = new ProtocolBuilder(new AesCryptoService(
            "676F6C64636172643030323530323533"));

        byte[] read = builder.BuildNegativeReadResponse(0x9FD1A793, 1, 2, 3);
        byte[] write = builder.BuildNegativeWriteResponse(0x9FD1A793, 1, 2, 3);
        byte[] byTime = builder.BuildNegativeReadRecordsByTimeResponse(
            0x9FD1A793, 1, 2, 3, 0x70F2);
        byte[] recent = builder.BuildNegativeReadRecentRecordsResponse(
            0x9FD1A793, 1, 2, 3, 0x70F2);

        var parser = new FrameParser(new AesCryptoService(AesKey));
        static MeterFrame Parse(FrameParser parser, byte[] packet)
        {
            var buffer = new ReadOnlySequence<byte>(packet);
            Assert.True(parser.TryParse(ref buffer, out var parsed, out _, out var reason), reason);
            return Assert.IsType<MeterFrame>(parsed);
        }

        var parsedRead = Parse(parser, read);
        var parsedWrite = Parse(parser, write);
        var parsedByTime = Parse(parser, byTime);
        var parsedRecent = Parse(parser, recent);
        Assert.Equal(0x02, read[6]);
        Assert.Equal(0x02, write[6]);
        Assert.Equal(0x02, byTime[6]);
        Assert.Equal(0x02, recent[6]);
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(parsedRead.DecryptedData.AsSpan(6, 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(parsedWrite.DecryptedData.AsSpan(6, 2)));
        Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16BigEndian(parsedByTime.DecryptedData.AsSpan(6, 2)));
        Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16BigEndian(parsedRecent.DecryptedData.AsSpan(6, 2)));
        Assert.Equal((byte)0xFF, parsedRead.DecryptedData[11]);
        Assert.Equal((byte)0xFF, parsedWrite.DecryptedData[11]);
        Assert.Equal((byte)0xFF, parsedByTime.DecryptedData[13]);
        Assert.Equal((byte)0xFF, parsedRecent.DecryptedData[13]);
        Assert.All(new[] { read, write, byTime, recent }, packet =>
            Assert.Equal(0x16, packet[^1]));
    }

    [Fact]
    public void FrameParser_ParsesOfficialRemoteHandshakeResponseVector()
    {
        var parser = new FrameParser(new AesCryptoService(
            "676F6C64636172643030323530323533"));
        byte[] raw = Convert.FromHexString(
            "680500002A01027EDFFC051800D1BA253D8199ABB21EDC7A843C9425A40A5744777D82BA7EAA7BA02116");
        var buffer = new ReadOnlySequence<byte>(raw);

        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal((byte)0x02, frame!.ControlCode);
        Assert.Equal(
            "09020C000000000001000000000000000000000000006001F438",
            Convert.ToHexString(frame.DecryptedData));
    }

    [Fact]
    public void FrameParser_ParsesOfficialPeriodicReportingFirstFrameVector()
    {
        var parser = new FrameParser(new AesCryptoService(
            "676F6C64636172643030323530323533"));
        const string hex =
            "68040000CA0201" +
            "BA516C55E4F9304C324FF43C053614051BF841F4843F7B885E050FDABDC79E4835AC818AA83B8901C7307612BAF02263" +
            "251E6AC8BA6408EEE4F5D7BA6F5E332F351CBFCFF13B150D92FEF3411EEF105EEAE2854CFB8EF5C48A3BA5C7FA919BA5" +
            "E46ECE255A8A7F5A3414AE8B1AE03F89286A7970E585C58F31FE10A17CBF2F218168B7A12010D96F8AC159AD931AD0F3" +
            "E7B0D6B271E8404826DFFFD458EC175CD6CE70E0FFC61F0BA142CC1E9B8FC78F5ED9AA7BF6746AA68C97995CA7C85C6C" +
            "209516";
        var buffer = new ReadOnlySequence<byte>(Convert.FromHexString(hex));

        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal((byte)0x04, frame!.Type);
        Assert.Equal((byte)0x01, frame.ControlCode);
        Assert.Equal(0x6001F438u, frame.SessionId);
        Assert.Equal((ushort)0x0001, frame.FrameNo);
        Assert.Equal(
            "6001F438000100AE01000005B0640600000000000170F231000101000733000000001300000000000000000000000000FFFFFFFF000000000000000000000000000000000000000000B05C0A00000000000000000000B0700380070570EE5A000101000200016000000101000001017000000101000001178500000101000000054A00000101000000054C00000101000000054C00000101000000054C00000101000000054C000001010000001F4E00031011200000054E01",
            Convert.ToHexString(frame.DecryptedData));
    }

    [Fact]
    public void FrameParser_ParsesOfficialTimeReadRequestVector()
    {
        var parser = new FrameParser(new AesCryptoService(AesKey));
        byte[] raw = Convert.FromHexString(
            "680400001A0202CA4E10177BFD8498F7A5A94EAA9653B74F7016");
        var buffer = new ReadOnlySequence<byte>(raw);

        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal((byte)0x04, frame!.Type);
        Assert.Equal((byte)0x02, frame.ControlCode);
        Assert.Equal(0x6001F438u, frame.SessionId);
        Assert.Equal((ushort)0x0001, frame.FrameNo);
        Assert.Equal("6001F43800010003040000010002", Convert.ToHexString(frame.DecryptedData));
    }

    [Fact]
    public void FrameParser_ParsesOfficialTimeReadResponseVector()
    {
        var parser = new FrameParser(new AesCryptoService(AesKey));
        byte[] raw = Convert.FromHexString(
            "680400002A0301734D68A9EC1F4148B6FF5009270F4A237ED4152DB3D523D2E6EB2BC66BBFBE9B1F5B16");
        var buffer = new ReadOnlySequence<byte>(raw);

        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal((byte)0x04, frame!.Type);
        Assert.Equal((byte)0x01, frame.ControlCode);
        Assert.Equal(0x6001F438u, frame.SessionId);
        Assert.Equal((ushort)0x0002, frame.FrameNo);
        Assert.Equal(
            "6001F43800020009840000010002000101000846",
            Convert.ToHexString(frame.DecryptedData));
    }
}
