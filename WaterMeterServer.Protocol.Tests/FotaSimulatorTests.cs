using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using WaterMeterServer.Domain.Constants;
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

    [Theory]
    [InlineData("success")]
    [InlineData("crc-retry")]
    [InlineData("resume")]
    [InlineData("download-failure")]
    [InlineData("install-failure")]
    public void SimulatorOptionsParseEveryDocumentedScenario(string scenario)
    {
        var options = SimulatorOptions.Parse(
        [
            "--host", "127.0.0.1",
            "--port", "502",
            "--meter-id", "000000000001",
            "--key", AesKey,
            "--scenario", scenario
        ]);

        var expected = Enum.Parse<SimulationScenario>(scenario.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true);
        Assert.Equal(expected, options.Scenario);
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
