using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Protocol;
using WaterMeterServer.FotaSimulator;

namespace WaterMeterServer.Protocol.Tests;

public sealed class FotaSimulatorTests
{
    private const string AesKey = "676F6C64636172643030323530323533";

    [Fact]
    public async Task DownloadFailureScenarioReportsFailureAndValidatesEndFrame()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = ServeDownloadFailureAsync(listener, timeout.Token);
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 10,
            SimulationScenario.DownloadFailure);

        try
        {
            await new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token);
            await server.WaitAsync(timeout.Token);
            Assert.Contains(output, line => line.Contains("Download failure status accepted", StringComparison.Ordinal));
            Assert.Contains(output, line => line.Contains("Handshake accepted", StringComparison.Ordinal));
        }
        finally
        {
            timeout.Cancel();
        }
    }

    [Fact]
    public async Task HandshakeFailureScenarioAcceptsExplicitServerRejection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peer = ServeHandshakeFailureAsync(listener, timeout.Token);
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 5,
            SimulationScenario.HandshakeFailure);

        await Task.WhenAll(
            new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token),
            peer);

        Assert.Contains(output, line =>
            line.Contains("Handshake rejected with the expected failure status", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(SequenceFaultMode.MidGap)]
    [InlineData(SequenceFaultMode.SessionMismatch)]
    [InlineData(SequenceFaultMode.FrameRegression)]
    public async Task SequenceFailureScenarioAcceptsServerRejectionOfConfiguredFault(
        SequenceFaultMode sequenceFault)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 5,
            SimulationScenario.SequenceFailure, sequenceFault: sequenceFault);

        await Task.WhenAll(
            new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token),
            ServeSequenceFailureAsync(listener, sequenceFault, timeout.Token));

        Assert.Contains(output, line =>
            line.Contains($"Sequence fault {sequenceFault} rejected as expected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DuplicateReportScenarioAcceptsExactCachedResponseReplay()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 5,
            SimulationScenario.DuplicateReport);

        await Task.WhenAll(
            new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token),
            ServeDuplicateReportAsync(listener, timeout.Token));

        Assert.Contains(output, line =>
            line.Contains("received the exact cached response", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvalidObjectScenarioSendsFramed70F2WithWrongLengthAndAcceptsEndFrame()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 5,
            SimulationScenario.InvalidObject);

        await Task.WhenAll(
            new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token),
            ServeInvalidObjectAsync(listener, timeout.Token));

        Assert.Contains(output, line => line.Contains("48-byte payload was ignored", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReadCommandScenarioRespondsToServerRequestWithoutUsingServerPacketBuilder()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var peer = ServeReadCommandAsync(listener, timeout.Token);
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 10,
            SimulationScenario.ReadCommand, 0x70DA, [0x02], socketWriteChunkSize: 2,
            socketWriteDelayMilliseconds: 1);

        try
        {
            await Task.WhenAll(
                new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token),
                peer);
            Assert.Contains(output, line => line.Contains("Read command received", StringComparison.Ordinal));
            Assert.Contains(output, line => line.Contains("Read response accepted", StringComparison.Ordinal));
        }
        finally
        {
            timeout.Cancel();
        }
    }

    [Fact]
    public async Task ReadCommandScenarioCanReturnProtocolNegativeResponse()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var peer = ServeReadCommandAsync(listener, timeout.Token, expectNegative: true);
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 10,
            SimulationScenario.ReadCommand, 0x70DA, commandResponseRejected: true);

        try
        {
            await Task.WhenAll(
                new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token),
                peer);
            Assert.Contains(output, line => line.Contains("Negative read response accepted", StringComparison.Ordinal));
        }
        finally
        {
            timeout.Cancel();
        }
    }

    [Fact]
    public void SimulatorOptions_ConfigureFragmentedSocketWrites()
    {
        var options = SimulatorOptions.Parse([
            "--meter-id", "000000000001",
            "--key", AesKey,
            "--scenario", "read-command",
            "--socket-write-chunk-size", "2",
            "--socket-write-delay-ms", "1",
            "--read-response-rejected", "true"]);

        Assert.Equal(2, options.SocketWriteChunkSize);
        Assert.Equal(1, options.SocketWriteDelayMilliseconds);
        Assert.True(options.CommandResponseRejected);
    }

    [Theory]
    [InlineData(FrameFaultMode.BadCrc, "CRC mismatch")]
    [InlineData(FrameFaultMode.BadLength, "Invalid frame length: 65535")]
    [InlineData(FrameFaultMode.BadTail, "Invalid frame tail")]
    [InlineData(FrameFaultMode.InvalidPadding, "AES payload decryption failed")]
    public async Task MalformedReportScenarioEmitsFramesRejectedByProtocolParser(
        FrameFaultMode faultMode,
        string expectedFailure)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var parserPeer = VerifyMalformedReportAsync(listener, timeout.Token);
        var output = new List<string>();
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 5,
            SimulationScenario.MalformedReport, faultMode: faultMode);

        await new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token);
        var failureReason = await parserPeer.WaitAsync(timeout.Token);

        Assert.Contains(expectedFailure, failureReason, StringComparison.Ordinal);
        Assert.Contains(output, line => line.Contains("No server response received", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(SimulationScenario.Success, 0x01, 0x05)]
    [InlineData(SimulationScenario.CrcRetry, 0x01, 0x05)]
    [InlineData(SimulationScenario.Resume, 0x01, 0x05)]
    [InlineData(SimulationScenario.InstallFailure, 0x01, 0x06)]
    public async Task TransferScenariosCompleteAndReportExpectedStatuses(
        SimulationScenario scenario,
        byte expectedAcceptance,
        byte expectedInstallation)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server = ServeTransferAsync(listener, scenario, expectedAcceptance, expectedInstallation, timeout.Token);
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 4, 15, scenario);

        try
        {
            await new FotaTerminalSimulator(options, _ => { }).RunAsync(timeout.Token);
            var duplicateChunkRequested = await server.WaitAsync(timeout.Token);
            Assert.Equal(scenario == SimulationScenario.CrcRetry, duplicateChunkRequested);
        }
        finally
        {
            timeout.Cancel();
        }
    }

    [Fact]
    public async Task ReconnectResumeScenarioResendsUnacknowledgedChunkWithout430C()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var output = new List<string>();
        var server = ServeReconnectResumeAsync(listener, timeout.Token);
        var options = SimulatorOptions.Create(
            IPAddress.Loopback.ToString(), port, "000000000001", AesKey, 256, 15,
            SimulationScenario.ReconnectResume);

        await new FotaTerminalSimulator(options, output.Add).RunAsync(timeout.Token);
        await server.WaitAsync(timeout.Token);

        Assert.Contains("Simulating TCP disconnect after receiving offset 256 without ACK.", output);
        Assert.Contains("Reconnecting; server should resend unacknowledged offset 256.", output);
        Assert.Equal(2, output.Count(line => line.Contains(
            "4307 received directly after reconnect. Offset=256, Length=256", StringComparison.Ordinal)));
        Assert.Contains("4307 received. Offset=512, Length=88", output);
        Assert.Contains(output, line => line.Contains(
            "Download ACK (4304 status 0x03) accepted after reconnect", StringComparison.Ordinal));
        Assert.Equal(3, output.Count(line => line.StartsWith("Handshake accepted.", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("crc-retry")]
    [InlineData("resume")]
    [InlineData("reconnect-resume")]
    [InlineData("download-failure")]
    [InlineData("install-failure")]
    [InlineData("read-command")]
    [InlineData("malformed-report")]
    [InlineData("handshake-failure")]
    [InlineData("sequence-failure")]
    [InlineData("duplicate-report")]
    [InlineData("invalid-object")]
    public void SimulatorOptionsParseEveryDocumentedScenario(string scenario)
    {
        var options = SimulatorOptions.Parse(
        [
            "--host", "127.0.0.1",
            "--port", "502",
            "--meter-id", "000000000001",
            "--key", AesKey,
            "--scenario", scenario,
            "--object-id", "70DA",
            "--response-base64", "Ag=="
        ]);

        var expected = Enum.Parse<SimulationScenario>(scenario.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true);
        Assert.Equal(expected, options.Scenario);
        Assert.Equal((ushort)0x70DA, options.CommandObjectId);
        Assert.Equal(new byte[] { 0x02 }, options.CommandResponsePayload);
    }

    private static async Task ServeDownloadFailureAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        var sessionId = 0x1234ABCDu;

        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(ProtocolConstants.TypeHandshake, handshake.Type);
        var handshakeResponse = ((IProtocolBuilder)builder).BuildHandshakeResponse(
            handshake.Mid, sessionId, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess);
        await stream.WriteAsync(handshakeResponse, cancellationToken);

        var initialReport = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(sessionId, initialReport.SessionId);
        Assert.Equal(ProtocolConstants.ControlReporting, initialReport.ControlCode);
        var upgradeRequest = builder.BuildWriteFirmwareRequest(
            sessionId, initialReport.Mid, 1, 0, "02605302", "02605303");
        await stream.WriteAsync(upgradeRequest, cancellationToken);

        var failureReport = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(sessionId, failureReport.SessionId);
        Assert.True(FotaPayloadParser.TryFindReportedObject(
            failureReport.DecryptedData, FirmwareObjectIds.UpgradeStatus, out var status));
        Assert.Equal(new byte[] { 0x04, 0x03, 0x00, 0x00 }, status);

        var endFrame = builder.BuildEndFrameResponse(sessionId, failureReport.Mid, 2, 0);
        await stream.WriteAsync(endFrame, cancellationToken);
    }

    private static async Task ServeHandshakeFailureAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(ProtocolConstants.TypeHandshake, handshake.Type);
        var rejection = ((IProtocolBuilder)builder).BuildHandshakeResponse(
            handshake.Mid,
            0,
            handshake.DecryptedData,
            ProtocolConstants.HandshakeFailure);
        await stream.WriteAsync(rejection, cancellationToken);
    }

    private static async Task ServeSequenceFailureAsync(TcpListener listener, CancellationToken cancellationToken)
        => await ServeSequenceFailureAsync(listener, SequenceFaultMode.MidGap, cancellationToken);

    private static async Task ServeSequenceFailureAsync(
        TcpListener listener,
        SequenceFaultMode sequenceFault,
        CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        const uint sessionId = 0x1234ABCD;
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        await stream.WriteAsync(
            ((IProtocolBuilder)builder).BuildHandshakeResponse(
                handshake.Mid, sessionId, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess),
            cancellationToken);

        var firstReport = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(ProtocolConstants.ControlReporting, firstReport.ControlCode);
        await stream.WriteAsync(
            builder.BuildEndFrameResponse(sessionId, firstReport.Mid, 1, 0),
            cancellationToken);

        var skippedMidReport = await ReadFrameAsync(stream, parser, cancellationToken);
        switch (sequenceFault)
        {
            case SequenceFaultMode.MidGap:
                Assert.Equal((byte)(firstReport.Mid + 2), skippedMidReport.Mid);
                Assert.Equal(sessionId, skippedMidReport.SessionId);
                Assert.Equal((ushort)2, skippedMidReport.FrameNo);
                break;
            case SequenceFaultMode.SessionMismatch:
                Assert.Equal((byte)(firstReport.Mid + 1), skippedMidReport.Mid);
                Assert.Equal(sessionId ^ 1, skippedMidReport.SessionId);
                Assert.Equal((ushort)2, skippedMidReport.FrameNo);
                break;
            case SequenceFaultMode.FrameRegression:
                Assert.Equal((byte)(firstReport.Mid + 1), skippedMidReport.Mid);
                Assert.Equal(sessionId, skippedMidReport.SessionId);
                Assert.Equal((ushort)1, skippedMidReport.FrameNo);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(sequenceFault));
        }
        await stream.WriteAsync(
            builder.BuildEndFrameResponse(skippedMidReport.SessionId, skippedMidReport.Mid, 2, 1),
            cancellationToken);
    }

    private static async Task ServeDuplicateReportAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        const uint sessionId = 0x1234ABCD;
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        await stream.WriteAsync(
            ((IProtocolBuilder)builder).BuildHandshakeResponse(
                handshake.Mid, sessionId, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess),
            cancellationToken);

        var firstReport = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(ProtocolConstants.ControlReporting, firstReport.ControlCode);
        var cachedResponse = builder.BuildReadCommandRequest(
            sessionId,
            firstReport.Mid,
            frameNumber: 1,
            requestNumber: 42,
            commands: [new DeviceCommandLog { CommandId = 0x70DA }]);
        await stream.WriteAsync(cachedResponse, cancellationToken);

        var duplicateReport = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(firstReport.Mid, duplicateReport.Mid);
        Assert.Equal(firstReport.SessionId, duplicateReport.SessionId);
        Assert.Equal(firstReport.FrameNo, duplicateReport.FrameNo);
        Assert.Equal(firstReport.DecryptedData, duplicateReport.DecryptedData);
        await stream.WriteAsync(cachedResponse, cancellationToken);
    }

    private static async Task ServeInvalidObjectAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        const uint sessionId = 0x1234ABCD;
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        await stream.WriteAsync(
            ((IProtocolBuilder)builder).BuildHandshakeResponse(
                handshake.Mid, sessionId, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess),
            cancellationToken);

        var report = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(ProtocolConstants.ControlReporting, report.ControlCode);
        Assert.True(FotaPayloadParser.TryFindReportedObject(report.DecryptedData, 0x70F2, out var objectPayload));
        Assert.Equal(48, objectPayload.Length);
        await stream.WriteAsync(builder.BuildEndFrameResponse(sessionId, report.Mid, 1, 0), cancellationToken);
    }

    private static async Task<string> VerifyMalformedReportAsync(
        TcpListener listener,
        CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        await stream.WriteAsync(
            ((IProtocolBuilder)builder).BuildHandshakeResponse(
                handshake.Mid, 0x1234ABCD, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess),
            cancellationToken);

        using var received = new MemoryStream();
        var buffer = new byte[512];
        while (true)
        {
            int count = await stream.ReadAsync(buffer, cancellationToken);
            if (count == 0)
                break;
            received.Write(buffer, 0, count);
        }

        var input = new ReadOnlySequence<byte>(received.ToArray());
        Assert.False(parser.TryParse(ref input, out _, out _, out var failureReason));
        return Assert.IsType<string>(failureReason);
    }

    private static async Task ServeReadCommandAsync(
        TcpListener listener,
        CancellationToken cancellationToken,
        bool expectNegative = false)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        const uint sessionId = 0x1234ABCD;

        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = client.GetStream();
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        var handshakeResponse = ((IProtocolBuilder)builder).BuildHandshakeResponse(
            handshake.Mid, sessionId, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess);
        await stream.WriteAsync(handshakeResponse, cancellationToken);

        var initialReport = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(sessionId, initialReport.SessionId);
        Assert.Equal(ProtocolConstants.ControlReporting, initialReport.ControlCode);
        Assert.Equal(0, initialReport.DecryptedData[11]);

        var command = builder.BuildReadCommandRequest(
            sessionId,
            initialReport.Mid,
            frameNumber: 1,
            requestNumber: 42,
            commands: [new DeviceCommandLog { CommandId = 0x70DA }]);
        await stream.WriteAsync(command, cancellationToken);

        var response = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(sessionId, response.SessionId);
        Assert.Equal((ushort)(expectNegative ? 1 : 4),
            BinaryPrimitives.ReadUInt16BigEndian(response.DecryptedData.AsSpan(6, 2)));
        Assert.Equal(ProtocolConstants.FunCodeResponseReadData, response.DecryptedData[8]);
        Assert.Equal((ushort)42, BinaryPrimitives.ReadUInt16BigEndian(response.DecryptedData.AsSpan(9, 2)));
        if (expectNegative)
        {
            Assert.Equal((byte)0xFF, response.DecryptedData[11]);
            Assert.Equal(12, response.DecryptedData.Length);
        }
        else
        {
            Assert.Equal((byte)1, response.DecryptedData[11]);
            Assert.Equal((ushort)0x70DA, BinaryPrimitives.ReadUInt16BigEndian(response.DecryptedData.AsSpan(12, 2)));
            Assert.Equal(15, response.DecryptedData.Length);
            Assert.Equal((byte)0x02, response.DecryptedData[14]);
        }

        await stream.WriteAsync(builder.BuildEndFrameResponse(sessionId, response.Mid, 2, 0), cancellationToken);
    }

    private static async Task<bool> ServeTransferAsync(
        TcpListener listener,
        SimulationScenario scenario,
        byte expectedAcceptance,
        byte expectedInstallation,
        CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        const int firmwareSize = 8;
        var serverFrameNumber = (ushort)0;
        var sessionId = 0x1234ABCDu;
        var seenOffsets = new HashSet<uint>();
        var duplicateChunkRequested = false;

        using (var firstClient = await listener.AcceptTcpClientAsync(cancellationToken))
        {
            var stream = firstClient.GetStream();
            await AcceptHandshakeAsync(stream, parser, builder, sessionId, cancellationToken);

            var initialReport = await ReadFrameAsync(stream, parser, cancellationToken);
            Assert.Equal(sessionId, initialReport.SessionId);
            Assert.Equal(ProtocolConstants.ControlReporting, initialReport.ControlCode);
            await stream.WriteAsync(builder.BuildWriteFirmwareRequest(
                sessionId, initialReport.Mid, ++serverFrameNumber, 0, "02605302", "02605303"), cancellationToken);

            var acceptanceReport = await ReadFrameAsync(stream, parser, cancellationToken);
            Assert.True(FotaPayloadParser.TryFindReportedObject(
                acceptanceReport.DecryptedData, FirmwareObjectIds.UpgradeStatus, out var acceptance));
            Assert.Equal(expectedAcceptance, acceptance[0]);
            var firmwareInfoMid = acceptanceReport.Mid;
            await stream.WriteAsync(builder.BuildFirmwareInfo(
                sessionId, firmwareInfoMid, ++serverFrameNumber, 0, "02605303", firmwareSize, 0x12345678), cancellationToken);

            uint offset = scenario == SimulationScenario.Resume ? 4u : 0u;
            while (offset < firmwareSize)
            {
                var segmentRequest = await ReadFrameAsync(stream, parser, cancellationToken);
                Assert.True(FotaPayloadParser.TryFindReportedObject(
                    segmentRequest.DecryptedData, FirmwareObjectIds.Segmentation, out var segmentation));
                Assert.True(FotaPayloadParser.TryFindReportedObject(
                    segmentRequest.DecryptedData, FirmwareObjectIds.FirmwareInfo, out _));
                var requestedOffset = BinaryPrimitives.ReadUInt32BigEndian(segmentation.AsSpan(0, 4));
                var requestedLength = BinaryPrimitives.ReadUInt32BigEndian(segmentation.AsSpan(4, 4));
                Assert.Equal(offset, requestedOffset);
                Assert.InRange(requestedLength, 1u, 4u);
                duplicateChunkRequested |= !seenOffsets.Add(requestedOffset);
                var chunk = Enumerable.Range(0, checked((int)requestedLength))
                    .Select(index => (byte)(requestedOffset + index)).ToArray();
                var requestSequence = BinaryPrimitives.ReadUInt16BigEndian(segmentRequest.DecryptedData.AsSpan(9, 2));
                await stream.WriteAsync(builder.BuildFirmwareChunkResponse(
                    sessionId, segmentRequest.Mid, ++serverFrameNumber, requestSequence,
                    checked((int)requestedOffset), chunk), cancellationToken);

                if (scenario != SimulationScenario.CrcRetry || duplicateChunkRequested)
                    offset += requestedLength;
            }

            var downloadedReport = await ReadFrameAsync(stream, parser, cancellationToken);
            Assert.True(FotaPayloadParser.TryFindReportedObject(
                downloadedReport.DecryptedData, FirmwareObjectIds.UpgradeStatus, out var downloadedStatus));
            Assert.Equal((byte)0x03, downloadedStatus[0]);
            await stream.WriteAsync(builder.BuildEndFrameResponse(
                sessionId, downloadedReport.Mid, ++serverFrameNumber, 0), cancellationToken);
        }

        var installationSessionId = sessionId + 1;
        using (var installationClient = await listener.AcceptTcpClientAsync(cancellationToken))
        {
            var stream = installationClient.GetStream();
            await AcceptHandshakeAsync(stream, parser, builder, installationSessionId, cancellationToken);
            var installationReport = await ReadFrameAsync(stream, parser, cancellationToken);
            Assert.True(FotaPayloadParser.TryFindReportedObject(
                installationReport.DecryptedData, FirmwareObjectIds.UpgradeStatus, out var installationStatus));
            Assert.Equal(expectedInstallation, installationStatus[0]);
            await stream.WriteAsync(builder.BuildEndFrameResponse(
                installationSessionId, installationReport.Mid, 1, 0), cancellationToken);
        }

        return duplicateChunkRequested;
    }

    private static async Task ServeReconnectResumeAsync(
        TcpListener listener,
        CancellationToken cancellationToken)
    {
        var crypto = new AesCryptoService(AesKey);
        var parser = new FrameParser(crypto);
        var builder = new ProtocolBuilder(crypto);
        var sessionId = 0x22334450u;

        for (var connection = 0; connection < 2; connection++)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            var stream = client.GetStream();
            ushort serverFrameNumber = 0;
            await AcceptHandshakeAsync(stream, parser, builder, sessionId + (uint)connection, cancellationToken);

            var initialReport = await ReadFrameAsync(stream, parser, cancellationToken);
            Assert.Equal(ProtocolConstants.ControlReporting, initialReport.ControlCode);
            ushort requestSequence = BinaryPrimitives.ReadUInt16BigEndian(initialReport.DecryptedData.AsSpan(9, 2));
            const uint requestedOffset = 256;
            const uint requestedLength = 256;
            var chunk = Enumerable.Range(0, checked((int)requestedLength))
                .Select(index => (byte)(requestedOffset + index)).ToArray();
            await stream.WriteAsync(builder.BuildFirmwareChunkResponse(
                sessionId + (uint)connection,
                initialReport.Mid,
                ++serverFrameNumber,
                requestSequence,
                checked((int)requestedOffset),
                chunk), cancellationToken);

            if (connection == 1)
            {
                var segmentRequest = await ReadFrameAsync(stream, parser, cancellationToken);
                Assert.True(FotaPayloadParser.TryFindReportedObject(
                    segmentRequest.DecryptedData, FirmwareObjectIds.Segmentation, out var segmentation));
                var nextOffset = BinaryPrimitives.ReadUInt32BigEndian(segmentation.AsSpan(0, 4));
                var nextLength = BinaryPrimitives.ReadUInt32BigEndian(segmentation.AsSpan(4, 4));
                Assert.Equal(512u, nextOffset);
                Assert.Equal(88u, nextLength);
                var nextRequestSequence = BinaryPrimitives.ReadUInt16BigEndian(segmentRequest.DecryptedData.AsSpan(9, 2));
                var nextChunk = Enumerable.Range(0, checked((int)nextLength))
                    .Select(index => (byte)(nextOffset + index)).ToArray();
                await stream.WriteAsync(builder.BuildFirmwareChunkResponse(
                    sessionId + 1,
                    segmentRequest.Mid,
                    ++serverFrameNumber,
                    nextRequestSequence,
                    checked((int)nextOffset),
                    nextChunk), cancellationToken);

                var downloadComplete = await ReadFrameAsync(stream, parser, cancellationToken);
                Assert.True(FotaPayloadParser.TryFindReportedObject(
                    downloadComplete.DecryptedData, FirmwareObjectIds.UpgradeStatus, out var status));
                Assert.Equal((byte)0x03, status[0]);
                await stream.WriteAsync(builder.BuildEndFrameResponse(
                    sessionId + 1, downloadComplete.Mid, ++serverFrameNumber, 0), cancellationToken);
            }
        }

        using (var installationClient = await listener.AcceptTcpClientAsync(cancellationToken))
        {
            var stream = installationClient.GetStream();
            await AcceptHandshakeAsync(stream, parser, builder, sessionId + 2, cancellationToken);
            var installationReport = await ReadFrameAsync(stream, parser, cancellationToken);
            Assert.True(FotaPayloadParser.TryFindReportedObject(
                installationReport.DecryptedData, FirmwareObjectIds.UpgradeStatus, out var status));
            Assert.Equal((byte)0x05, status[0]);
            await stream.WriteAsync(builder.BuildEndFrameResponse(
                sessionId + 2, installationReport.Mid, 1, 0), cancellationToken);
        }
    }

    private static async Task AcceptHandshakeAsync(
        NetworkStream stream,
        FrameParser parser,
        ProtocolBuilder builder,
        uint sessionId,
        CancellationToken cancellationToken)
    {
        var handshake = await ReadFrameAsync(stream, parser, cancellationToken);
        Assert.Equal(ProtocolConstants.TypeHandshake, handshake.Type);
        var response = ((IProtocolBuilder)builder).BuildHandshakeResponse(
            handshake.Mid, sessionId, handshake.DecryptedData, ProtocolConstants.HandshakeSuccess);
        await stream.WriteAsync(response, cancellationToken);
    }

    private static async Task<MeterFrame> ReadFrameAsync(
        NetworkStream stream,
        FrameParser parser,
        CancellationToken cancellationToken)
    {
        var prefix = new byte[5];
        await stream.ReadExactlyAsync(prefix, cancellationToken);
        var length = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(3, 2));
        Assert.InRange(length, 10, 4096);
        var packet = new byte[length];
        prefix.CopyTo(packet, 0);
        await stream.ReadExactlyAsync(packet.AsMemory(5), cancellationToken);
        var sequence = new ReadOnlySequence<byte>(packet);
        var parsed = parser.TryParse(ref sequence, out var frame, out _, out var failureReason);
        Assert.True(parsed, failureReason);
        return Assert.IsType<MeterFrame>(frame);
    }
}
