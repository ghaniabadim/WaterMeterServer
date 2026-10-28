using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Protocol;
using WaterMeterServer.Infrastructure.Persistence;
using NodaTime;

namespace WaterMeterServer.Networking
{
    public class TcpServer
    {
        private readonly int _port;
        private readonly IProtocolFrameParser _parser;
        private readonly ILogger<TcpServer> _logger;
        private readonly FrameDispatcher _dispatcher;
        private readonly LogQueue _logQueue;
        private readonly SystemEventLogger _systemEventLogger;
        private readonly ISessionManager _sessionManager;
        private readonly IServiceScopeFactory? _scopeFactory;
        private readonly SemaphoreSlim _connectionSlots;
        private readonly TimeSpan _idleTimeout;
        private readonly int _readBufferBytes;
        private readonly int _maxBufferedBytes;
        private readonly Func<Stream, Stream>? _outboundStreamFactory;
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _connectionTasks = new();

        public TcpServer(
            int port,
            IProtocolFrameParser parser,
            FrameDispatcher dispatcher,
            ILogger<TcpServer> logger,
            LogQueue logQueue,
            SystemEventLogger systemEventLogger,
            ISessionManager sessionManager,
            int maxConnections,
            TimeSpan idleTimeout,
            int readBufferBytes,
            int maxBufferedBytes = 65536,
            IServiceScopeFactory? scopeFactory = null,
            Func<Stream, Stream>? outboundStreamFactory = null)
        {
            if (maxConnections <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxConnections));
            if (idleTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(idleTimeout));
            if (readBufferBytes is < 256 or > 65536)
                throw new ArgumentOutOfRangeException(nameof(readBufferBytes));
            if (maxBufferedBytes < parser.MaximumFrameLength + readBufferBytes || maxBufferedBytes > 8 * 1024 * 1024)
                throw new ArgumentOutOfRangeException(nameof(maxBufferedBytes),
                    "The input buffer must fit one maximum-sized frame plus one read chunk and be at most 8 MiB.");

            _port = port;
            _parser = parser;
            _dispatcher = dispatcher;
            _logger = logger;
            _logQueue = logQueue;
            _systemEventLogger = systemEventLogger;
            _sessionManager = sessionManager;
            _scopeFactory = scopeFactory;
            _connectionSlots = new SemaphoreSlim(maxConnections, maxConnections);
            _idleTimeout = idleTimeout;
            _readBufferBytes = readBufferBytes;
            _maxBufferedBytes = maxBufferedBytes;
            _outboundStreamFactory = outboundStreamFactory;
        }

        public async Task StartAsync(CancellationToken ct)
        {
            var listener = new TcpListener(IPAddress.Any, _port);
            listener.Start();
            _logger.LogInformation("Server started on port {Port}", _port);

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    Socket socket;
                    try
                    {
                        socket = await listener.AcceptSocketAsync(ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    if (!_connectionSlots.Wait(0))
                    {
                        _logger.LogWarning("Rejecting connection from {RemoteEndPoint}; connection limit reached.",
                            socket.RemoteEndPoint);
                        socket.Dispose();
                        continue;
                    }

                    StartConnection(socket, ct);
                }
            }
            finally
            {
                listener.Stop();
                var activeTasks = _connectionTasks.Values.Select(x => x.Task).ToArray();
                if (activeTasks.Length > 0)
                    await Task.WhenAll(activeTasks);

                _logger.LogInformation("TCP server stopped; all tracked connections have closed.");
            }
        }

        private void StartConnection(Socket socket, CancellationToken serverCancellation)
        {
            var connectionId = Guid.NewGuid();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_connectionTasks.TryAdd(connectionId, completion))
            {
                socket.Dispose();
                throw new InvalidOperationException("Could not track accepted TCP connection.");
            }

            var connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
            _ = RunConnectionAsync(socket, connectionId, completion, connectionCancellation);
        }

        private async Task RunConnectionAsync(
            Socket socket,
            Guid connectionId,
            TaskCompletionSource completion,
            CancellationTokenSource connectionCancellation)
        {
            try
            {
                await HandleConnectionAsync(socket, connectionCancellation);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled connection task failure for {ConnectionId}", connectionId);
                socket.Dispose();
            }
            finally
            {
                connectionCancellation.Dispose();
                _connectionSlots.Release();
                completion.TrySetResult();
                _connectionTasks.TryRemove(connectionId, out _);
            }
        }

        private async Task HandleConnectionAsync(Socket socket, CancellationTokenSource connectionCancellation)
        {
            var context = new ConnectionContext
            {
                RemoteEndPoint = socket.RemoteEndPoint as IPEndPoint,
                ConnectionCancellation = connectionCancellation
            };

            using var stream = new NetworkStream(socket, ownsSocket: true);
            var outboundStream = _outboundStreamFactory?.Invoke(stream) ?? stream;
            var inputPipe = new Pipe(new PipeOptions(
                pauseWriterThreshold: _maxBufferedBytes,
                resumeWriterThreshold: _maxBufferedBytes / 2,
                minimumSegmentSize: _readBufferBytes,
                useSynchronizationContext: false));
            var reader = inputPipe.Reader;
            var writer = PipeWriter.Create(outboundStream, new StreamPipeWriterOptions(leaveOpen: true));
            context.Reader = reader;
            context.Writer = writer;
            var inputPump = FillInputPipeAsync(stream, inputPipe.Writer, connectionCancellation.Token);

            try
            {
                _logger.LogInformation("New client connected: {Ip}", context.RemoteEndPoint);
                await ProcessLinesAsync(context, connectionCancellation.Token);
            }
            catch (OperationCanceledException) when (connectionCancellation.IsCancellationRequested)
            {
                _logger.LogInformation("Connection cancelled: {ConnectionId}, MeterId={MeterId}",
                    context.ConnectionId, context.MeterId);
            }
            catch (Exception ex)
            {
                await FinalizePreparedCommandAttemptsAsync(
                    context, sent: context.PreparedCommandsFlushed, error: ex.Message);
                _logger.LogError(ex, "Connection error for {Ip}", context.RemoteEndPoint);
                await _systemEventLogger.LogEventAsync(
                    WaterMeterServer.Domain.Entities.LogLevel.Error,
                    "Networking",
                    $"Connection error for {context.RemoteEndPoint}.",
                    ex.ToString());
            }
            finally
            {
                connectionCancellation.Cancel();
                if (context.MeterId != null && context.SessionId.HasValue)
                {
                    _sessionManager.UnregisterActiveConnection(
                        context.MeterId,
                        context.SessionId.Value,
                        connectionCancellation);
                }

                _logger.LogInformation("Client disconnected: {Ip}, ConnectionId={ConnectionId}, MeterId={MeterId}",
                    context.RemoteEndPoint, context.ConnectionId, context.MeterId);

                try { await reader.CompleteAsync(); } catch (Exception ex) { _logger.LogDebug(ex, "Reader completion failed."); }
                try { await writer.CompleteAsync(); } catch (Exception ex) { _logger.LogDebug(ex, "Writer completion failed."); }
                try { await inputPump; }
                catch (OperationCanceledException) when (connectionCancellation.IsCancellationRequested) { }
                catch (Exception ex) { _logger.LogDebug(ex, "TCP input pump completion failed."); }
                try { await inputPipe.Writer.CompleteAsync(); } catch (Exception ex) { _logger.LogDebug(ex, "Input pipe completion failed."); }
            }
        }

        private async Task FillInputPipeAsync(NetworkStream stream, PipeWriter destination, CancellationToken cancellationToken)
        {
            Exception? completionError = null;
            try
            {
                while (true)
                {
                    var memory = destination.GetMemory(_readBufferBytes);
                    var bytesRead = await stream.ReadAsync(memory[.._readBufferBytes], cancellationToken);
                    if (bytesRead == 0)
                        break;

                    destination.Advance(bytesRead);
                    var flush = await destination.FlushAsync(cancellationToken);
                    if (flush.IsCompleted || flush.IsCanceled)
                        break;
                }
            }
            catch (Exception ex)
            {
                completionError = ex;
                throw;
            }
            finally
            {
                await destination.CompleteAsync(completionError);
            }
        }

        private async Task ProcessLinesAsync(ConnectionContext context, CancellationToken cancellationToken)
        {
            MeterFrame? retryFrame = null;
            while (true)
            {
                ReadResult result;
                using (var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    var waitTimeout = _idleTimeout;
                    if (context.ReadCommandRetryAtUtc is DateTime retryAt)
                    {
                        var untilRetry = retryAt - DateTime.UtcNow;
                        waitTimeout = untilRetry > TimeSpan.Zero ? untilRetry : TimeSpan.FromMilliseconds(1);
                    }
                    readCancellation.CancelAfter(waitTimeout);
                    try
                    {
                        result = await context.Reader.ReadAsync(readCancellation.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        if (context.ReadCommandRetryAtUtc is DateTime scheduledRetryAt &&
                            DateTime.UtcNow < scheduledRetryAt)
                        {
                            continue;
                        }

                        if (context.ReadCommandRetryAtUtc is DateTime dueAt && DateTime.UtcNow >= dueAt)
                        {
                            if (context.ReadCommandAttemptsOnConnection >= CommandRetryPolicy.MaximumAttempts)
                            {
                                _logger.LogWarning(
                                    "Read command timed out after {Attempts} attempts on the active TCP connection. Meter={MeterId}, Session={SessionId}",
                                    context.ReadCommandAttemptsOnConnection,
                                    context.MeterId,
                                    context.SessionId);
                                context.ReadCommandRetryAtUtc = null;
                                continue;
                            }

                            if (retryFrame != null)
                            {
                                var retryResponse = await _dispatcher.RetryPendingReadCommandAsync(retryFrame, context);
                                if (retryResponse != null)
                                {
                                    await context.Writer.WriteAsync(retryResponse, cancellationToken);
                                    await context.Writer.FlushAsync(cancellationToken);
                                    context.PreparedCommandsFlushed = context.PreparedCommandAttemptIds.Count > 0;
                                    await FinalizePreparedCommandAttemptsAsync(context, sent: true, error: null);
                                    await _logQueue.Writer.WriteAsync(new CommunicationLog
                                    {
                                        MeterId = context.MeterId ?? "UNKNOWN",
                                        ConnectionId = context.ConnectionId ?? "UNKNOWN_CONNECTION",
                                        Direction = "Outbound",
                                        RawData = retryResponse,
                                        FrameType = ProtocolConstants.TypeTransport,
                                        ControlCode = retryResponse.Length > 6 ? retryResponse[6] : null,
                                        Mid = retryResponse.Length > 5 ? retryResponse[5] : null,
                                        SessionId = context.SessionId,
                                        Result = "RetrySent",
                                        Timestamp = DateTime.UtcNow
                                    }, cancellationToken);
                                }
                                else
                                {
                                    context.ReadCommandRetryAtUtc = DateTime.UtcNow + TimeSpan.FromSeconds(1);
                                }
                            }
                            else
                            {
                                context.ReadCommandRetryAtUtc = DateTime.UtcNow + TimeSpan.FromSeconds(1);
                            }
                            continue;
                        }

                        _logger.LogInformation(
                            "Closing idle TCP connection {ConnectionId} after {IdleTimeout}.",
                            context.ConnectionId,
                            _idleTimeout);
                        return;
                    }
                }

                var buffer = result.Buffer;

                try
                {
                    if (result.IsCanceled)
                        break;

                    MeterFrame? frame;
                    byte[]? data;
                    string? failureReason;
                    while (true)
                    {
                        var parsed = _parser.TryParse(ref buffer, out frame, out data, out failureReason);
                        if (!parsed)
                        {
                            if (failureReason == null)
                                break;

                            await _logQueue.Writer.WriteAsync(new CommunicationLog
                            {
                                MeterId = context.MeterId ?? "UNKNOWN",
                                ConnectionId = context.ConnectionId ?? "UNKNOWN_CONNECTION",
                                Direction = "Inbound",
                                RawData = data ?? Array.Empty<byte>(),
                                Result = "Rejected",
                                ErrorReason = failureReason,
                                Timestamp = DateTime.UtcNow
                            }, cancellationToken);
                            await _systemEventLogger.LogEventAsync(
                                WaterMeterServer.Domain.Entities.LogLevel.Warning,
                                "Protocol",
                                $"Rejected frame on connection {context.ConnectionId ?? "UNKNOWN_CONNECTION"}: {failureReason}");
                            continue;
                        }

                        if (frame != null)
                        {
                            var startedAt = Stopwatch.GetTimestamp();
                            var response = await _dispatcher.DispatchAsync(frame, context);
                            if (response != null && context.CurrentState == ConnectionContext.TransportState.SendingCommand)
                                retryFrame = frame;

                            var meterId = context.MeterId ?? "UNKNOWN";
                            var connectionId = context.ConnectionId ?? "UNKNOWN_CONNECTION";
                            await _logQueue.Writer.WriteAsync(new CommunicationLog
                            {
                                MeterId = meterId,
                                ConnectionId = connectionId,
                                Direction = "Inbound",
                                RawData = data!,
                                FrameType = frame.Type,
                                ProtocolVersion = frame.Version,
                                ControlCode = frame.ControlCode,
                                Mid = frame.Mid,
                                SessionId = frame.Type == ProtocolConstants.TypeTransport ? frame.SessionId : null,
                                FrameNumber = frame.Type == ProtocolConstants.TypeTransport ? frame.FrameNo : null,
                                RequestSequence = TryGetRequestSequence(frame),
                                FunctionCode = TryGetFunctionCode(frame),
                                Result = "Processed",
                                ProcessingDurationMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                                Timestamp = DateTime.UtcNow
                            }, cancellationToken);

                            if (response != null)
                            {
                                await context.Writer.WriteAsync(response, cancellationToken);
                                await context.Writer.FlushAsync(cancellationToken);
                                context.PreparedCommandsFlushed = context.PreparedCommandAttemptIds.Count > 0;
                                await FinalizePreparedCommandAttemptsAsync(context, sent: true, error: null);

                                await _logQueue.Writer.WriteAsync(new CommunicationLog
                                {
                                    MeterId = meterId,
                                    ConnectionId = connectionId,
                                    Direction = "Outbound",
                                    RawData = response,
                                    FrameType = ProtocolConstants.TypeTransport,
                                    ProtocolVersion = 0,
                                    ControlCode = response.Length > 6 ? response[6] : null,
                                    Mid = response.Length > 5 ? response[5] : null,
                                    SessionId = frame.Type == ProtocolConstants.TypeTransport ? frame.SessionId : null,
                                    FrameNumber = frame.Type == ProtocolConstants.TypeTransport ? frame.FrameNo : null,
                                    Result = "Sent",
                                    Timestamp = DateTime.UtcNow
                                }, cancellationToken);

                                if (context.CurrentState == ConnectionContext.TransportState.EndConnection)
                                {
                                    _logger.LogInformation("Communication ended for {MeterId}; closing socket.", context.MeterId);
                                    return;
                                }
                            }
                        }
                    }

                    if (buffer.Length > _parser.MaximumFrameLength)
                    {
                        _logger.LogWarning(
                            "Closing connection {ConnectionId}: {BufferedBytes} unconsumed bytes exceed maximum frame length {MaximumFrameLength}.",
                            context.ConnectionId,
                            buffer.Length,
                            _parser.MaximumFrameLength);
                        return;
                    }

                    if (result.IsCompleted)
                        break;
                }
                finally
                {
                    context.Reader.AdvanceTo(buffer.Start, buffer.End);
                }
            }
        }

        private async Task FinalizePreparedCommandAttemptsAsync(ConnectionContext context, bool sent, string? error)
        {
            if (context.PreparedCommandAttemptIds.Count == 0) return;
            if (_scopeFactory is null)
                throw new InvalidOperationException("A service scope factory is required to finalize command attempts.");
            var attemptIds = context.PreparedCommandAttemptIds.ToArray();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
                var attempts = await db.DeviceCommandAttempts
                    .Include(x => x.DeviceCommandLog)
                    .Where(x => attemptIds.Contains(x.Id) && x.Outcome == "Prepared")
                    .ToListAsync();
                var now = SystemClock.Instance.GetCurrentInstant();
                foreach (var attempt in attempts)
                {
                    attempt.Outcome = sent ? "Sent" : "WriteFailedUnknown";
                    attempt.SentAt = sent ? now : null;
                    attempt.Error = sent ? null : error;
                    if (sent) attempt.DeviceCommandLog.SentAt = now;
                }
                var readAttempts = attempts.Where(attempt => attempt.DeviceCommandLog.FunctionCode is
                    ProtocolConstants.FunCodeReadData or
                    ProtocolConstants.FunCodeReadRecordsByTime or
                    ProtocolConstants.FunCodeReadRecentRecords).ToArray();
                if (sent && readAttempts.Length > 0)
                {
                    context.ReadCommandAttemptsOnConnection = readAttempts.Max(attempt => attempt.AttemptNumber);
                    context.ReadCommandRetryAtUtc = DateTime.UtcNow + CommandRetryPolicy.RetryInterval;
                    _logger.LogInformation(
                        "Scheduled server-initiated read retry {Attempt}/{MaximumAttempts} in {RetryInterval}. Meter={MeterId}, Session={SessionId}",
                        context.ReadCommandAttemptsOnConnection,
                        CommandRetryPolicy.MaximumAttempts,
                        CommandRetryPolicy.RetryInterval,
                        context.MeterId,
                        context.SessionId);
                }
                else
                {
                    context.ReadCommandAttemptsOnConnection = 0;
                    context.ReadCommandRetryAtUtc = null;
                }
                await db.SaveChangesAsync();
                context.PreparedCommandAttemptIds.Clear();
                context.PreparedCommandsFlushed = false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Could not finalize {Count} prepared command attempt(s); their outcome remains ambiguous.",
                    attemptIds.Length);
                throw;
            }
        }

        private static ushort? TryGetRequestSequence(MeterFrame frame)
        {
            if (frame.Type != ProtocolConstants.TypeTransport || frame.DecryptedData.Length < 11)
                return null;
            return BinaryPrimitives.ReadUInt16BigEndian(frame.DecryptedData.AsSpan(9, 2));
        }

        private static byte? TryGetFunctionCode(MeterFrame frame)
        {
            if (frame.Type != ProtocolConstants.TypeTransport || frame.DecryptedData.Length < 9)
                return null;
            return (byte)(frame.DecryptedData[8] & 0x1F);
        }
    }
}
