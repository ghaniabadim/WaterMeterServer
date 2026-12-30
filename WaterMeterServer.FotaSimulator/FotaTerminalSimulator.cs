using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.FotaSimulator
{
    public sealed class FotaTerminalSimulator
    {
        private readonly SimulatorOptions _options;
        private readonly AesCryptoService _crypto;
        private readonly Action<string> _log;
        private byte _mid;
        private ushort _terminalFrameNumber;
        private uint _sessionId;

        public FotaTerminalSimulator(
            SimulatorOptions options,
            Action<string>? log = null)
        {
            _options = options;
            _crypto = new AesCryptoService(options.AesKey);
            _log = log ?? Console.WriteLine;
        }

        public async Task RunAsync(CancellationToken cancellationToken = default)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            try
            {
                if (_options.Scenario is SimulationScenario.ReadCommand or SimulationScenario.ReadCommandRetry or SimulationScenario.ReadCommandRetryLateResponse)
                {
                    await RunReadCommandAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.MalformedReport)
                {
                    await RunMalformedReportAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.HandshakeFailure)
                {
                    await RunHandshakeFailureAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.SequenceFailure)
                {
                    await RunSequenceFailureAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.DuplicateReport)
                {
                    await RunDuplicateReportAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.InvalidObject)
                {
                    await RunInvalidObjectAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.InstallFailure)
                {
                    await RunTransferAsync(timeout.Token);
                    await ReportInstallationResultAsync(0x06, timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.DownloadFailure)
                {
                    await RunDownloadFailureAsync(timeout.Token);
                    return;
                }

                if (_options.Scenario is SimulationScenario.ReconnectResume)
                {
                    await RunReconnectResumeAsync(timeout.Token);
                    await ReportInstallationResultAsync(0x05, timeout.Token);
                    return;
                }

                await RunTransferAsync(timeout.Token);
                await ReportInstallationResultAsync(0x05, timeout.Token);
            }
            catch (OperationCanceledException) when (
                timeout.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"FOTA simulation exceeded the {_options.TimeoutSeconds}-second timeout.");
            }
        }

        public async Task<TcpClient> OpenLoadConnectionAsync(CancellationToken cancellationToken)
        {
            ResetConnectionCounters();
            return await ConnectAndHandshakeAsync(cancellationToken);
        }

        public async Task<DateTime> SendLoadTelemetryAsync(TcpClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (_sessionId == 0)
                throw new InvalidOperationException("Open the simulated load connection before sending telemetry.");

            var payload = new byte[TelemetryParser.PayloadLength70F2];
            var now = DateTime.UtcNow;
            payload[0] = Utils.ByteToBcd(now.Year % 100);
            payload[1] = Utils.ByteToBcd(now.Month);
            payload[2] = Utils.ByteToBcd(now.Day);
            payload[3] = Utils.ByteToBcd(now.Hour);
            payload[4] = Utils.ByteToBcd(now.Minute);
            payload[5] = Utils.ByteToBcd(now.Second);
            var report = BuildReport(NextMid(), new ReportedObject(0x70F2, payload));
            await SendAsync(client.GetStream(), report, cancellationToken);
            var response = await ReadFrameAsync(client.GetStream(), cancellationToken);
            ValidateResponseMid(report[5], response);
            ValidateEndFrame(response);
            return now;
        }

        private async Task RunTransferAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();

            byte initialMid = NextMid();
            await SendAsync(
                stream,
                BuildReport(initialMid, Array.Empty<ReportedObject>()),
                cancellationToken);
            ReceivedFrame upgradeRequestFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(initialMid, upgradeRequestFrame);
            byte[] upgradeRequest = ReadSingleDistributedObject(
                upgradeRequestFrame,
                FirmwareObjectIds.UpgradeRequest);
            EnsureLength(upgradeRequest, 9, FirmwareObjectIds.UpgradeRequest);

            _log(
                $"430C received. Target={Convert.ToHexString(upgradeRequest.AsSpan(1, 4))}, Current={Convert.ToHexString(upgradeRequest.AsSpan(5, 4))}");

            byte acceptanceStatus = 0x01;
            byte statusMid = NextMid();
            await SendAsync(
                stream,
                BuildReport(
                    statusMid,
                    new ReportedObject(
                        FirmwareObjectIds.UpgradeStatus,
                        new byte[] { acceptanceStatus, 0x00, 0x00, 0x00 })),
                cancellationToken);

            ReceivedFrame firmwareInfoFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(statusMid, firmwareInfoFrame);
            byte[] firmwareInfo = ReadSingleDistributedObject(
                firmwareInfoFrame,
                FirmwareObjectIds.FirmwareInfo);
            EnsureLength(firmwareInfo, 12, FirmwareObjectIds.FirmwareInfo);

            int firmwareSize = checked((int)BinaryPrimitives.ReadUInt32BigEndian(
                firmwareInfo.AsSpan(4, 4)));
            uint firmwareCrc32 = BinaryPrimitives.ReadUInt32BigEndian(
                firmwareInfo.AsSpan(8, 4));
            _log(
                $"4305 received. Size={firmwareSize}, CRC32=0x{firmwareCrc32:X8}");

            int offset = _options.Scenario == SimulationScenario.Resume
                ? _options.ChunkSize
                : 0;
            bool retriedFirstChunk = false;
            while (offset < firmwareSize)
            {
                int requestedLength = Math.Min(_options.ChunkSize, firmwareSize - offset);
                byte segmentMid = NextMid();
                await SendAsync(
                    stream,
                    BuildSegmentRequest(segmentMid, firmwareInfo, offset, requestedLength),
                    cancellationToken);

                ReceivedFrame chunkFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(segmentMid, chunkFrame);
                byte[] chunkObject = ReadSingleDistributedObject(
                    chunkFrame,
                    FirmwareObjectIds.DataStructure);
                ValidateChunk(chunkObject, offset, requestedLength);

                _log($"4307 received. Offset={offset}, Length={requestedLength}");

                if (_options.Scenario == SimulationScenario.CrcRetry && !retriedFirstChunk)
                {
                    retriedFirstChunk = true;
                    _log($"Retrying offset {offset} to simulate terminal CRC rejection.");
                    continue;
                }

                offset += requestedLength;
            }

            byte completedMid = NextMid();
            await SendAsync(
                stream,
                BuildReport(
                    completedMid,
                    new ReportedObject(
                        FirmwareObjectIds.UpgradeStatus,
                        new byte[] { 0x03, 0x00, 0x00, 0x00 })),
                cancellationToken);
            ReceivedFrame endFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(completedMid, endFrame);
            ValidateEndFrame(endFrame);
            _log("Download complete status accepted; server issued End Frame.");
        }

        private async Task RunReconnectResumeAsync(CancellationToken cancellationToken)
        {
            byte[] firstUpgradeRequest;
            byte[] firstFirmwareInfo;

            // Transfer one chunk, then close the socket to model a lost connection.
            using (TcpClient firstClient = await ConnectAndHandshakeAsync(cancellationToken))
            {
                NetworkStream stream = firstClient.GetStream();
                byte initialMid = NextMid();
                await SendAsync(stream, BuildReport(initialMid, Array.Empty<ReportedObject>()), cancellationToken);

                ReceivedFrame requestFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(initialMid, requestFrame);
                firstUpgradeRequest = ReadSingleDistributedObject(
                    requestFrame,
                    FirmwareObjectIds.UpgradeRequest);
                EnsureLength(firstUpgradeRequest, 9, FirmwareObjectIds.UpgradeRequest);
                _log("430C received on initial connection.");

                byte acceptanceMid = NextMid();
                await SendAsync(
                    stream,
                    BuildReport(
                        acceptanceMid,
                        new ReportedObject(
                            FirmwareObjectIds.UpgradeStatus,
                            new byte[] { 0x01, 0x00, 0x00, 0x00 })),
                    cancellationToken);

                ReceivedFrame infoFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(acceptanceMid, infoFrame);
                firstFirmwareInfo = ReadSingleDistributedObject(
                    infoFrame,
                    FirmwareObjectIds.FirmwareInfo);
                EnsureLength(firstFirmwareInfo, 12, FirmwareObjectIds.FirmwareInfo);

                int firmwareSize = checked((int)BinaryPrimitives.ReadUInt32BigEndian(
                    firstFirmwareInfo.AsSpan(4, 4)));
                int firstLength = Math.Min(_options.ChunkSize, firmwareSize);
                byte firstSegmentMid = NextMid();
                await SendAsync(
                    stream,
                    BuildSegmentRequest(firstSegmentMid, firstFirmwareInfo, 0, firstLength),
                    cancellationToken);

                ReceivedFrame firstChunkFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(firstSegmentMid, firstChunkFrame);
                byte[] firstChunk = ReadSingleDistributedObject(
                    firstChunkFrame,
                    FirmwareObjectIds.DataStructure);
                ValidateChunk(firstChunk, 0, firstLength);
                _log($"4307 received before reconnect. Offset=0, Length={firstLength}");
            }

            // A reconnect creates a new authenticated session. The server must repeat
            // 430C for the same operation; the terminal reports its persisted offset below.
            ResetConnectionCounters();
            using (TcpClient resumedClient = await ConnectAndHandshakeAsync(cancellationToken))
            {
                NetworkStream stream = resumedClient.GetStream();
                byte initialMid = NextMid();
                await SendAsync(stream, BuildReport(initialMid, Array.Empty<ReportedObject>()), cancellationToken);

                ReceivedFrame requestFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(initialMid, requestFrame);
                byte[] resumedUpgradeRequest = ReadSingleDistributedObject(
                    requestFrame,
                    FirmwareObjectIds.UpgradeRequest);
                EnsureLength(resumedUpgradeRequest, 9, FirmwareObjectIds.UpgradeRequest);
                if (!firstUpgradeRequest.AsSpan().SequenceEqual(resumedUpgradeRequest))
                {
                    throw new InvalidDataException("Reconnect changed the active firmware request identity.");
                }
                _log("430C received again after reconnect for the same target.");

                byte acceptanceMid = NextMid();
                await SendAsync(
                    stream,
                    BuildReport(
                        acceptanceMid,
                        new ReportedObject(
                            FirmwareObjectIds.UpgradeStatus,
                            new byte[] { 0x01, 0x00, 0x00, 0x00 })),
                    cancellationToken);

                ReceivedFrame infoFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(acceptanceMid, infoFrame);
                byte[] resumedFirmwareInfo = ReadSingleDistributedObject(
                    infoFrame,
                    FirmwareObjectIds.FirmwareInfo);
                EnsureLength(resumedFirmwareInfo, 12, FirmwareObjectIds.FirmwareInfo);
                if (!firstFirmwareInfo.AsSpan().SequenceEqual(resumedFirmwareInfo))
                {
                    throw new InvalidDataException("Reconnect changed the active firmware image metadata.");
                }

                int firmwareSize = checked((int)BinaryPrimitives.ReadUInt32BigEndian(
                    resumedFirmwareInfo.AsSpan(4, 4)));
                int offset = Math.Min(_options.ChunkSize, firmwareSize);
                while (offset < firmwareSize)
                {
                    int requestedLength = Math.Min(_options.ChunkSize, firmwareSize - offset);
                    byte segmentMid = NextMid();
                    await SendAsync(
                        stream,
                        BuildSegmentRequest(segmentMid, resumedFirmwareInfo, offset, requestedLength),
                        cancellationToken);

                    ReceivedFrame chunkFrame = await ReadFrameAsync(stream, cancellationToken);
                    ValidateResponseMid(segmentMid, chunkFrame);
                    byte[] chunkObject = ReadSingleDistributedObject(
                        chunkFrame,
                        FirmwareObjectIds.DataStructure);
                    ValidateChunk(chunkObject, offset, requestedLength);
                    _log($"4307 received after reconnect. Offset={offset}, Length={requestedLength}");
                    offset += requestedLength;
                }

                byte completedMid = NextMid();
                await SendAsync(
                    stream,
                    BuildReport(
                        completedMid,
                        new ReportedObject(
                            FirmwareObjectIds.UpgradeStatus,
                            new byte[] { 0x03, 0x00, 0x00, 0x00 })),
                    cancellationToken);
                ReceivedFrame endFrame = await ReadFrameAsync(stream, cancellationToken);
                ValidateResponseMid(completedMid, endFrame);
                ValidateEndFrame(endFrame);
                _log("Download complete after reconnect; server issued End Frame.");
            }
        }

        private async Task RunDownloadFailureAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();

            byte initialMid = NextMid();
            await SendAsync(
                stream,
                BuildReport(initialMid, Array.Empty<ReportedObject>()),
                cancellationToken);
            ReceivedFrame upgradeRequestFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(initialMid, upgradeRequestFrame);
            ReadSingleDistributedObject(upgradeRequestFrame, FirmwareObjectIds.UpgradeRequest);

            byte failureMid = NextMid();
            await SendAsync(
                stream,
                BuildReport(
                    failureMid,
                    new ReportedObject(
                        FirmwareObjectIds.UpgradeStatus,
                        new byte[] { 0x04, 0x03, 0x00, 0x00 })),
                cancellationToken);
            ReceivedFrame endFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(failureMid, endFrame);
            ValidateEndFrame(endFrame);
            _log("Download failure status accepted; server issued End Frame.");
        }

        private async Task RunReadCommandAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();

            byte reportMid = NextMid();
            await SendAsync(stream, BuildReport(reportMid), cancellationToken);

            ReceivedFrame command = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(reportMid, command);
            if (command.Type != ProtocolConstants.TypeTransport ||
                command.Control != ProtocolConstants.ControlDistribution ||
                command.Plaintext.Length < 14 ||
                BinaryPrimitives.ReadUInt32BigEndian(command.Plaintext) != _sessionId ||
                command.Plaintext[8] != ProtocolConstants.FunCodeReadData)
            {
                throw new InvalidDataException("Expected a read command for the active terminal session.");
            }

            ushort requestSequence = BinaryPrimitives.ReadUInt16BigEndian(command.Plaintext.AsSpan(9, 2));
            byte commandCount = command.Plaintext[11];
            int declaredDataLength = BinaryPrimitives.ReadUInt16BigEndian(command.Plaintext.AsSpan(6, 2));
            if (commandCount != 1 || declaredDataLength != 1 + commandCount * 2 ||
                command.Plaintext.Length != 12 + commandCount * 2)
            {
                throw new InvalidDataException("This read-command scenario expects exactly one command object.");
            }

            ushort requestedObjectId = BinaryPrimitives.ReadUInt16BigEndian(command.Plaintext.AsSpan(12, 2));
            if (requestedObjectId != _options.CommandObjectId)
            {
                throw new InvalidDataException(
                    $"Server requested object 0x{requestedObjectId:X4}; simulator is configured for 0x{_options.CommandObjectId:X4}.");
            }

            _log($"Read command received. Object=0x{requestedObjectId:X4}, REQID={requestSequence}.");
            if (_options.Scenario is SimulationScenario.ReadCommandRetry or SimulationScenario.ReadCommandRetryLateResponse)
            {
                var retryCount = _options.Scenario == SimulationScenario.ReadCommandRetryLateResponse
                    ? CommandRetryPolicy.MaximumAttempts - 1
                    : 1;
                var previousFrameNumber = BinaryPrimitives.ReadUInt16BigEndian(command.Plaintext.AsSpan(4, 2));
                for (var retryNumber = 1; retryNumber <= retryCount; retryNumber++)
                {
                    var retry = await ReadFrameAsync(stream, cancellationToken);
                    ValidateResponseMid(reportMid, retry);
                    var retryFrameNumber = retry.Plaintext.Length >= 6
                        ? BinaryPrimitives.ReadUInt16BigEndian(retry.Plaintext.AsSpan(4, 2))
                        : (ushort)0;
                    if (retry.Type != ProtocolConstants.TypeTransport ||
                        retry.Control != ProtocolConstants.ControlDistribution ||
                        retry.Plaintext.Length != command.Plaintext.Length ||
                        !retry.Plaintext.AsSpan(0, 4).SequenceEqual(command.Plaintext.AsSpan(0, 4)) ||
                        !retry.Plaintext.AsSpan(6).SequenceEqual(command.Plaintext.AsSpan(6)) ||
                        retryFrameNumber <= previousFrameNumber)
                    {
                        throw new InvalidDataException("Timed read retry did not preserve command content and REQID while advancing the server frame number.");
                    }

                    command = retry;
                    previousFrameNumber = retryFrameNumber;
                    _log($"Timed read retry {retryNumber}/{retryCount} received on the same TCP session.");
                }

                if (_options.Scenario == SimulationScenario.ReadCommandRetryLateResponse)
                {
                    _log("Four read attempts sent; keeping TCP open for 36 seconds before the late response.");
                    using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    silence.CancelAfter(TimeSpan.FromSeconds(36));
                    try
                    {
                        var received = await stream.ReadAsync(new byte[1], silence.Token);
                        throw new InvalidDataException(received == 0
                            ? "Server closed TCP before the late response."
                            : "Server sent an unexpected fifth command or frame.");
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // No fifth send and no EOF during the final response window.
                    }
                }
            }

            byte responseMid = NextMid();
            if (_options.CommandResponseRejected)
            {
                await SendAsync(stream, BuildNegativeReadResponse(responseMid, requestSequence), cancellationToken);
            }
            else
            {
                await SendAsync(
                    stream,
                    BuildReport(
                        responseMid,
                        ProtocolConstants.FunCodeResponseReadData,
                        requestSequence,
                        false,
                        new ReportedObject(requestedObjectId, _options.CommandResponsePayload)),
                    cancellationToken);
            }

            if (_options.Scenario == SimulationScenario.ReadCommandRetryLateResponse)
            {
                _log("Late read response sent after all four attempts.");
                return;
            }

            ReceivedFrame endFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(responseMid, endFrame);
            ValidateEndFrame(endFrame);
            if (endFrame.Plaintext.Length < 4 ||
                BinaryPrimitives.ReadUInt32BigEndian(endFrame.Plaintext) != _sessionId)
            {
                throw new InvalidDataException("End Frame session ID does not match the active session.");
            }

            _log($"{(_options.CommandResponseRejected ? "Negative read response" : "Read response")} accepted for object 0x{requestedObjectId:X4}; server ended the session normally.");
        }

        private byte[] BuildNegativeReadResponse(byte mid, ushort requestSequence)
        {
            using var business = new MemoryStream();
            WriteUInt32(business, _sessionId);
            WriteUInt16(business, NextTerminalFrameNumber());
            WriteUInt16(business, 1); // Negative object-count marker after the function and request ID.
            business.WriteByte(ProtocolConstants.FunCodeResponseReadData);
            WriteUInt16(business, requestSequence);
            business.WriteByte(0xFF);
            return WrapPacket(
                ProtocolConstants.TypeTransport,
                mid,
                ProtocolConstants.ControlReporting,
                _crypto.Encrypt(business.ToArray()));
        }

        private async Task RunMalformedReportAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();
            byte mid = NextMid();
            byte[] report = BuildReport(mid);
            byte[] malformed = ApplyFault(report, mid, _options.FaultMode);
            await SendAsync(stream, malformed, cancellationToken);
            _log($"Malformed report sent with fault={_options.FaultMode}.");

            using var quietPeriod = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            quietPeriod.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                var response = await ReadFrameAsync(stream, quietPeriod.Token);
                throw new InvalidDataException(
                    $"Server responded to a malformed report with control 0x{response.Control:X2}.");
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested && quietPeriod.IsCancellationRequested)
            {
                _log("No server response received for malformed report, as expected.");
            }
            catch (EndOfStreamException)
            {
                _log("Server closed the connection after the malformed report, as expected.");
            }
        }

        private async Task RunHandshakeFailureAsync(CancellationToken cancellationToken)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(_options.Host, _options.Port, cancellationToken);
            NetworkStream stream = client.GetStream();
            byte mid = NextMid();
            await SendAsync(stream, BuildHandshakeRequest(mid), cancellationToken);

            ReceivedFrame response = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(mid, response);
            if (response.Type != ProtocolConstants.TypeHandshake || response.Plaintext.Length < 22)
                throw new InvalidDataException("Invalid handshake failure response.");

            ushort status = BinaryPrimitives.ReadUInt16BigEndian(response.Plaintext.AsSpan(20, 2));
            if (status != ProtocolConstants.HandshakeFailure)
            {
                throw new InvalidOperationException(
                    $"Expected handshake rejection 0x{ProtocolConstants.HandshakeFailure:X4}, got 0x{status:X4}.");
            }

            _log("Handshake rejected with the expected failure status.");
        }

        private async Task RunSequenceFailureAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();

            byte validMid = NextMid();
            await SendAsync(stream, BuildReport(validMid), cancellationToken);
            ReceivedFrame validResponse = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(validMid, validResponse);
            ValidateEndFrame(validResponse);

            byte faultMid = _options.SequenceFault == SequenceFaultMode.MidGap
                ? SkipOneMid()
                : NextMid();
            byte[] faultReport = _options.SequenceFault switch
            {
                SequenceFaultMode.MidGap => BuildReport(faultMid),
                SequenceFaultMode.SessionMismatch => BuildReportWithSequence(
                    faultMid, _sessionId ^ 1, NextTerminalFrameNumber()),
                SequenceFaultMode.FrameRegression => BuildReportWithSequence(
                    faultMid, _sessionId, GetRegressedTerminalFrameNumber()),
                _ => throw new ArgumentOutOfRangeException(nameof(_options.SequenceFault))
            };
            await SendAsync(stream, faultReport, cancellationToken);

            ReceivedFrame rejection = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(faultMid, rejection);
            uint expectedResponseSession = _options.SequenceFault == SequenceFaultMode.SessionMismatch
                ? _sessionId ^ 1
                : _sessionId;
            if (rejection.Type != ProtocolConstants.TypeTransport ||
                rejection.Control != ProtocolConstants.ControlEndFrame ||
                rejection.Plaintext.Length < 7 ||
                BinaryPrimitives.ReadUInt32BigEndian(rejection.Plaintext) != expectedResponseSession ||
                rejection.Plaintext[6] != 0x01)
            {
                throw new InvalidOperationException(
                    $"Expected the server to reject the {_options.SequenceFault} sequence fault.");
            }

            _log($"Sequence fault {_options.SequenceFault} rejected as expected.");
        }

        private async Task RunDuplicateReportAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();

            byte mid = NextMid();
            byte[] report = BuildReport(mid);
            await SendAsync(stream, report, cancellationToken);

            ReceivedFrame firstResponse = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(mid, firstResponse);
            ValidateDuplicateScenarioCommand(firstResponse);

            await SendAsync(stream, report, cancellationToken);
            ReceivedFrame duplicateResponse = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(mid, duplicateResponse);
            if (!firstResponse.Raw.AsSpan().SequenceEqual(duplicateResponse.Raw))
            {
                throw new InvalidDataException(
                    "The server did not replay the exact cached response for a duplicate report.");
            }

            _log($"Duplicate report MID 0x{mid:X2} received the exact cached response.");
        }

        private async Task RunInvalidObjectAsync(CancellationToken cancellationToken)
        {
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();
            byte mid = NextMid();
            await SendAsync(
                stream,
                BuildReport(mid, new ReportedObject(0x70F2, new byte[TelemetryParser.LegacyPayloadLength70F2 - 1])),
                cancellationToken);

            ReceivedFrame endFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(mid, endFrame);
            ValidateEndFrame(endFrame);
            if (endFrame.Plaintext.Length < 4 ||
                BinaryPrimitives.ReadUInt32BigEndian(endFrame.Plaintext) != _sessionId)
            {
                throw new InvalidDataException("End Frame session ID does not match the active session.");
            }

            _log("A framed 70F2 object with a 48-byte payload was ignored; the server ended the session normally.");
        }

        private void ValidateDuplicateScenarioCommand(ReceivedFrame response)
        {
            if (response.Type != ProtocolConstants.TypeTransport ||
                response.Control != ProtocolConstants.ControlDistribution ||
                response.Plaintext.Length < 14 ||
                BinaryPrimitives.ReadUInt32BigEndian(response.Plaintext) != _sessionId ||
                response.Plaintext[8] != ProtocolConstants.FunCodeReadData)
            {
                throw new InvalidDataException(
                    "The duplicate-report scenario requires a queued read command for this meter.");
            }
        }

        private byte[] ApplyFault(byte[] validReport, byte mid, FrameFaultMode faultMode)
        {
            if (faultMode == FrameFaultMode.InvalidPadding)
            {
                byte[] ciphertext;
                using (Aes aes = Aes.Create())
                {
                    aes.Key = Convert.FromHexString(_options.AesKey);
                    aes.Mode = CipherMode.ECB;
                    aes.Padding = PaddingMode.None;
                    using var encryptor = aes.CreateEncryptor();
                    ciphertext = encryptor.TransformFinalBlock(new byte[16], 0, 16);
                }

                return WrapPacket(
                    ProtocolConstants.TypeTransport,
                    mid,
                    ProtocolConstants.ControlReporting,
                    ciphertext);
            }

            byte[] malformed = validReport.ToArray();
            switch (faultMode)
            {
                case FrameFaultMode.BadCrc:
                    malformed[^3] ^= 0x01;
                    break;
                case FrameFaultMode.BadLength:
                    BinaryPrimitives.WriteUInt16BigEndian(malformed.AsSpan(3, 2), ushort.MaxValue);
                    break;
                case FrameFaultMode.BadTail:
                    malformed[^1] ^= 0x01;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(faultMode));
            }

            return malformed;
        }

        private async Task ReportInstallationResultAsync(
            byte status,
            CancellationToken cancellationToken)
        {
            ResetConnectionCounters();
            using TcpClient client = await ConnectAndHandshakeAsync(cancellationToken);
            NetworkStream stream = client.GetStream();

            byte statusMid = NextMid();
            await SendAsync(
                stream,
                BuildReport(
                    statusMid,
                    new ReportedObject(
                        FirmwareObjectIds.UpgradeStatus,
                        new byte[] { status, 0x00, 0x00, 0x00 })),
                cancellationToken);
            ReceivedFrame endFrame = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(statusMid, endFrame);
            ValidateEndFrame(endFrame);

            string result = status == 0x05 ? "installation success" : "installation failure";
            _log($"Final {result} status accepted; simulation finished.");
        }

        private async Task<TcpClient> ConnectAndHandshakeAsync(
            CancellationToken cancellationToken)
        {
            var client = new TcpClient();
            await client.ConnectAsync(_options.Host, _options.Port, cancellationToken);
            NetworkStream stream = client.GetStream();

            byte handshakeMid = NextMid();
            await SendAsync(
                stream,
                BuildHandshakeRequest(handshakeMid),
                cancellationToken);
            ReceivedFrame response = await ReadFrameAsync(stream, cancellationToken);
            ValidateResponseMid(handshakeMid, response);

            if (response.Type != ProtocolConstants.TypeHandshake ||
                response.Control != 0x02 ||
                response.Plaintext.Length < 26)
            {
                throw new InvalidDataException("Invalid handshake response.");
            }

            ushort status = BinaryPrimitives.ReadUInt16BigEndian(
                response.Plaintext.AsSpan(20, 2));
            if (status != ProtocolConstants.HandshakeSuccess)
            {
                throw new InvalidOperationException(
                    $"Handshake rejected with status 0x{status:X4}. Ensure the meter is registered.");
            }

            _sessionId = BinaryPrimitives.ReadUInt32BigEndian(
                response.Plaintext.AsSpan(22, 4));
            _log($"Handshake accepted. Session=0x{_sessionId:X8}");
            return client;
        }

        private byte[] BuildHandshakeRequest(byte mid)
        {
            byte[] business = new byte[41];
            BinaryPrimitives.WriteUInt16BigEndian(business, 0x0902);
            business[2] = (byte)_options.MeterId.Length;
            byte[] meterBytes = Utils.StringToBcd(_options.MeterId);
            meterBytes.CopyTo(business, 3);
            business[20] = 0x01;

            DateTime now = DateTime.UtcNow;
            business[21] = Utils.ByteToBcd(now.Year % 100);
            business[22] = Utils.ByteToBcd(now.Month);
            business[23] = Utils.ByteToBcd(now.Day);
            business[24] = Utils.ByteToBcd(now.Hour);
            business[25] = Utils.ByteToBcd(now.Minute);
            business[26] = Utils.ByteToBcd(now.Second);
            business[27] = 0x00;
            BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(32, 2), 0x0002);
            business[34] = 0x01;
            business[35] = 0x05;

            return WrapPacket(
                ProtocolConstants.TypeHandshake,
                mid,
                0x01,
                _crypto.Encrypt(business));
        }

        private byte[] BuildSegmentRequest(
            byte mid,
            byte[] firmwareInfo,
            int offset,
            int length)
        {
            byte[] segmentation = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(
                segmentation,
                checked((uint)offset));
            BinaryPrimitives.WriteUInt32BigEndian(
                segmentation.AsSpan(4, 4),
                checked((uint)length));

            return BuildReport(
                mid,
                new ReportedObject(FirmwareObjectIds.FirmwareInfo, firmwareInfo),
                new ReportedObject(FirmwareObjectIds.Segmentation, segmentation));
        }

        private byte[] BuildReport(byte mid, params ReportedObject[] objects)
            => BuildReport(mid, ProtocolConstants.ControlReporting, 0, objects);

        private byte[] BuildReport(
            byte mid,
            byte functionCode,
            ushort requestSequence,
            params ReportedObject[] objects)
            => BuildReport(mid, functionCode, requestSequence, true, objects);

        private byte[] BuildReport(
            byte mid,
            byte functionCode,
            ushort requestSequence,
            bool includeObjectLength,
            params ReportedObject[] objects)
        {
            return BuildReportWithSequence(mid, _sessionId, NextTerminalFrameNumber(),
                functionCode, requestSequence, includeObjectLength, objects);
        }

        private byte[] BuildReportWithSequence(
            byte mid,
            uint sessionId,
            ushort frameNumber,
            byte functionCode = ProtocolConstants.ControlReporting,
            ushort requestSequence = 0,
            bool includeObjectLength = true,
            params ReportedObject[] objects)
        {
            using var business = new MemoryStream();
            WriteUInt32(business, sessionId);
            WriteUInt16(business, frameNumber);

            int objectHeaderLength = includeObjectLength ? 3 : 2;
            int objectsLength = objects.Sum(item => objectHeaderLength + item.Content.Length);
            WriteUInt16(business, checked((ushort)(1 + objectsLength)));
            business.WriteByte(functionCode);
            WriteUInt16(business, requestSequence);
            business.WriteByte(checked((byte)objects.Length));

            foreach (ReportedObject item in objects)
            {
                if (item.Content.Length > byte.MaxValue)
                {
                    throw new InvalidOperationException(
                        $"Reported object 0x{item.Id:X4} exceeds 255 bytes.");
                }

                WriteUInt16(business, item.Id);
                if (includeObjectLength)
                    business.WriteByte((byte)item.Content.Length);
                business.Write(item.Content);
            }

            return WrapPacket(
                ProtocolConstants.TypeTransport,
                mid,
                ProtocolConstants.ControlReporting,
                _crypto.Encrypt(business.ToArray()));
        }

        private byte[] ReadSingleDistributedObject(
            ReceivedFrame frame,
            ushort expectedObjectId)
        {
            if (frame.Type == ProtocolConstants.TypeTransport &&
                frame.Control == ProtocolConstants.ControlEndFrame)
            {
                string reason = expectedObjectId == FirmwareObjectIds.UpgradeRequest
                    ? "Ensure an active FirmwareUpgradeRequest exists for the meter."
                    : "Inspect the WorkerService FOTA log and FirmwareUpgradeRequest.LastErrorMessage.";
                throw new InvalidOperationException(
                    $"Server ended the connection while waiting for object 0x{expectedObjectId:X4}. {reason}");
            }

            if (frame.Type != ProtocolConstants.TypeTransport ||
                frame.Control != ProtocolConstants.ControlDistribution ||
                frame.Plaintext.Length < 14)
            {
                throw new InvalidDataException(
                    $"Invalid data distribution frame. Type=0x{frame.Type:X2}, " +
                    $"Control=0x{frame.Control:X2}, PlaintextLength={frame.Plaintext.Length}, " +
                    $"Plaintext={Convert.ToHexString(frame.Plaintext)}");
            }

            uint sessionId = BinaryPrimitives.ReadUInt32BigEndian(frame.Plaintext);
            if (sessionId != _sessionId)
            {
                throw new InvalidDataException("Session ID mismatch in server response.");
            }

            byte functionCode = frame.Plaintext[8];
            if (functionCode != ProtocolConstants.FunCodeDataDistribution)
            {
                throw new InvalidDataException(
                    $"Unexpected function code 0x{functionCode:X2}.");
            }

            if (frame.Plaintext[11] != 0x01)
            {
                throw new InvalidDataException("Expected exactly one distributed object.");
            }

            ushort objectId = BinaryPrimitives.ReadUInt16BigEndian(
                frame.Plaintext.AsSpan(12, 2));
            if (objectId != expectedObjectId)
            {
                throw new InvalidDataException(
                    $"Expected object 0x{expectedObjectId:X4}, received 0x{objectId:X4}.");
            }

            int dataLength = BinaryPrimitives.ReadUInt16BigEndian(
                frame.Plaintext.AsSpan(6, 2));
            int contentLength = dataLength - 3;
            if (contentLength < 0 || 14 + contentLength > frame.Plaintext.Length)
            {
                throw new InvalidDataException("Invalid distributed object length.");
            }

            return frame.Plaintext.AsSpan(14, contentLength).ToArray();
        }

        private static void ValidateChunk(
            byte[] chunkObject,
            int expectedOffset,
            int expectedLength)
        {
            if (chunkObject.Length < 10)
            {
                throw new InvalidDataException("4307H content is too short.");
            }

            int offset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(chunkObject));
            int length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(
                chunkObject.AsSpan(4, 4)));
            if (offset != expectedOffset || length != expectedLength)
            {
                throw new InvalidDataException(
                    $"4307H mismatch. Expected offset/length {expectedOffset}/{expectedLength}, received {offset}/{length}.");
            }

            if (chunkObject.Length != 10 + length)
            {
                throw new InvalidDataException("4307H content length is inconsistent.");
            }

            ReadOnlySpan<byte> data = chunkObject.AsSpan(8, length);
            ushort receivedCrc = BinaryPrimitives.ReadUInt16BigEndian(
                chunkObject.AsSpan(8 + length, 2));
            ushort computedCrc = Crc16.Calculate(data);
            if (receivedCrc != computedCrc)
            {
                throw new InvalidDataException(
                    $"4307H CRC mismatch. Received 0x{receivedCrc:X4}, computed 0x{computedCrc:X4}.");
            }
        }

        private static void ValidateEndFrame(ReceivedFrame frame)
        {
            if (frame.Type != ProtocolConstants.TypeTransport ||
                frame.Control != ProtocolConstants.ControlEndFrame ||
                frame.Plaintext.Length < 12 ||
                frame.Plaintext[6] != 0x00 ||
                frame.Plaintext[9] != ProtocolConstants.FunCodeEndCommunication)
            {
                throw new InvalidDataException("Expected a normal communication End Frame.");
            }
        }

        private static void EnsureLength(byte[] content, int expected, ushort objectId)
        {
            if (content.Length != expected)
            {
                throw new InvalidDataException(
                    $"Object 0x{objectId:X4} length is {content.Length}; expected {expected}.");
            }
        }

        private static void ValidateResponseMid(byte sentMid, ReceivedFrame response)
        {
            if (response.Mid != sentMid)
            {
                throw new InvalidDataException(
                    $"MID mismatch. Sent 0x{sentMid:X2}, received 0x{response.Mid:X2}.");
            }
        }

        private async Task<ReceivedFrame> ReadFrameAsync(
            NetworkStream stream,
            CancellationToken cancellationToken)
        {
            byte[] prefix = new byte[5];
            await stream.ReadExactlyAsync(prefix, cancellationToken);

            if (prefix[0] != ProtocolConstants.Head)
            {
                throw new InvalidDataException("Invalid frame header.");
            }

            int totalLength = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(3, 2));
            if (totalLength < 10 || totalLength > 4096)
            {
                throw new InvalidDataException($"Invalid frame length {totalLength}.");
            }

            byte[] packet = new byte[totalLength];
            prefix.CopyTo(packet, 0);
            await stream.ReadExactlyAsync(
                packet.AsMemory(5, totalLength - 5),
                cancellationToken);

            if (packet[^1] != ProtocolConstants.Tail)
            {
                throw new InvalidDataException("Invalid frame tail.");
            }

            ushort receivedCrc = BinaryPrimitives.ReadUInt16BigEndian(
                packet.AsSpan(totalLength - 3, 2));
            ushort computedCrc = Crc16.Calculate(
                packet.AsSpan(5, totalLength - 8));
            if (receivedCrc != computedCrc)
            {
                throw new InvalidDataException(
                    $"Frame CRC mismatch. Received 0x{receivedCrc:X4}, computed 0x{computedCrc:X4}.");
            }

            var encrypted = new ReadOnlySequence<byte>(
                packet.AsMemory(7, totalLength - 10));
            byte[] plaintext = _crypto.Decrypt(encrypted);
            return new ReceivedFrame(
                packet[1],
                packet[5],
                packet[6],
                plaintext,
                packet);
        }

        private async Task SendAsync(
            NetworkStream stream,
            byte[] packet,
            CancellationToken cancellationToken)
        {
            int chunkSize = _options.SocketWriteChunkSize;
            if (chunkSize == 0 || chunkSize >= packet.Length)
            {
                await stream.WriteAsync(packet, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                return;
            }

            for (int offset = 0; offset < packet.Length; offset += chunkSize)
            {
                int length = Math.Min(chunkSize, packet.Length - offset);
                await stream.WriteAsync(packet.AsMemory(offset, length), cancellationToken);
                await stream.FlushAsync(cancellationToken);
                if (offset + length < packet.Length && _options.SocketWriteDelayMilliseconds > 0)
                {
                    await Task.Delay(_options.SocketWriteDelayMilliseconds, cancellationToken);
                }
            }
        }

        private byte[] WrapPacket(byte type, byte mid, byte control, byte[] encryptedData)
        {
            int totalLength = 10 + encryptedData.Length;
            byte[] packet = new byte[totalLength];
            packet[0] = ProtocolConstants.Head;
            packet[1] = type;
            packet[2] = 0x00;
            BinaryPrimitives.WriteUInt16BigEndian(
                packet.AsSpan(3, 2),
                checked((ushort)totalLength));
            packet[5] = mid;
            packet[6] = control;
            encryptedData.CopyTo(packet, 7);

            ushort crc = Crc16.Calculate(packet.AsSpan(5, totalLength - 8));
            BinaryPrimitives.WriteUInt16BigEndian(
                packet.AsSpan(totalLength - 3, 2),
                crc);
            packet[^1] = ProtocolConstants.Tail;
            return packet;
        }

        private byte NextMid()
        {
            if (_mid == byte.MaxValue)
            {
                throw new InvalidOperationException(
                    "MID exhausted; start a new simulated session.");
            }

            return ++_mid;
        }

        private byte SkipOneMid()
        {
            _ = NextMid();
            return NextMid();
        }

        private ushort NextTerminalFrameNumber()
        {
            if (_terminalFrameNumber == ushort.MaxValue)
            {
                throw new InvalidOperationException(
                    "Terminal frame number exhausted; start a new session.");
            }

            return ++_terminalFrameNumber;
        }

        private ushort GetRegressedTerminalFrameNumber()
        {
            _ = NextTerminalFrameNumber();
            return 1;
        }

        private void ResetConnectionCounters()
        {
            _mid = 0;
            _terminalFrameNumber = 0;
            _sessionId = 0;
        }

        private static void WriteUInt16(Stream stream, ushort value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
            stream.Write(buffer);
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
            stream.Write(buffer);
        }

        private sealed record ReportedObject(ushort Id, byte[] Content);

        private sealed record ReceivedFrame(
            byte Type,
            byte Mid,
            byte Control,
            byte[] Plaintext,
            byte[] Raw);
    }
}
