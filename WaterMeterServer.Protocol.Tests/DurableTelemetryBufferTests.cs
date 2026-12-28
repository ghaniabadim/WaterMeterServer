using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using System.Text.Json;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Infrastructure.Buffering;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Infrastructure.Stores;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class DurableTelemetryBufferTests
{
    [Fact]
    public void SecondProcessCannotOwnSameSpool()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-test-" + Guid.NewGuid());
        try
        {
            using var first = new DurableTelemetryBuffer(path);
            Assert.Throws<IOException>(() => new DurableTelemetryBuffer(path));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task UnacknowledgedRecordSurvivesReopenAndAcknowledgementRemovesIt()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-test-" + Guid.NewGuid());
        var record = new TelemetryRecord { DeviceId = 42, RecordedAt = Instant.FromUtc(2026, 10, 13, 12, 0),
            TerminalTime = Instant.FromUtc(2026, 10, 13, 11, 59), PositiveCumulative = 123.45,
            InstantaneousFlow = -2.1, PumpRunningTime = uint.MaxValue };
        try
        {
            using (var first = new DurableTelemetryBuffer(path))
            {
                await first.PushRecordAsync(record);
                Assert.Single(await first.PopRecordsAsync(10, CancellationToken.None));
            }
            using (var reopened = new DurableTelemetryBuffer(path))
            {
                var batch = await reopened.PopRecordsAsync(10, CancellationToken.None);
                var restored = Assert.Single(batch);
                Assert.Equal(record.RecordedAt, restored.RecordedAt);
                Assert.Equal(record.TerminalTime, restored.TerminalTime);
                Assert.Equal(record.PositiveCumulative, restored.PositiveCumulative);
                Assert.Equal(record.InstantaneousFlow, restored.InstantaneousFlow);
                Assert.Equal(record.PumpRunningTime, restored.PumpRunningTime);
                await reopened.AcknowledgeAsync(batch, CancellationToken.None);
            }
            using var empty = new DurableTelemetryBuffer(path);
            using var cancellation = new CancellationTokenSource(300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => empty.PopRecordsAsync(1, cancellation.Token));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task VersionOneTelemetrySpoolRecordLoadsWithoutInventingPeriodVolume()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-v1-compat-" + Guid.NewGuid());
        try
        {
            using (var writer = new DurableTelemetryBuffer(path))
            {
                // Materialize a V1 fixture with the original ten-value layout.
                var record = new TelemetryRecord
                {
                    DeviceId = 42,
                    RecordedAt = Instant.FromUtc(2026, 10, 13, 12, 0),
                    TerminalTime = Instant.FromUtc(2026, 10, 13, 11, 59),
                    RemainingAmount = 12345
                };
                var envelope = DurableTelemetryBuffer.Envelope.From(record);
                var legacyEnvelope = new
                {
                    Version = 1,
                    envelope.DeviceId,
                    envelope.RecordedAt,
                    envelope.TerminalTime,
                    envelope.SignalStrength,
                    envelope.PumpRunningTime,
                    envelope.Values,
                    envelope.ReportId
                };
                await File.WriteAllBytesAsync(Path.Combine(path, "legacy.json"),
                    JsonSerializer.SerializeToUtf8Bytes(legacyEnvelope));
            }

            using var reader = new DurableTelemetryBuffer(path);
            var restored = Assert.Single(await reader.PopRecordsAsync(10, CancellationToken.None));
            Assert.Equal(12345, restored.RemainingAmount);
            Assert.Null(restored.CurrentPeriodAllowedVolumeLiters);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
    }

    [Fact]
    public async Task CapacityFailureDoesNotAcceptOrDeleteRecords()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-test-" + Guid.NewGuid());
        try
        {
            using var buffer = new DurableTelemetryBuffer(path, 1);
            await Assert.ThrowsAsync<IOException>(async () => await buffer.PushRecordAsync(new TelemetryRecord()));
            Assert.Empty(Directory.GetFiles(path, "*.json"));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task ConcurrentMetersKeepAcceptedRecordsWhenSharedSpoolCapacityIsReached()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-concurrent-capacity-" + Guid.NewGuid());
        var recordedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        var capacitySample = new TelemetryRecord
        {
            DeviceId = 1001,
            ReportId = "meter-1001-report-000",
            RecordedAt = recordedAt,
            TerminalTime = recordedAt,
            PositiveCumulative = 12.5
        };
        var fileBytes = JsonSerializer.SerializeToUtf8Bytes(DurableTelemetryBuffer.Envelope.From(capacitySample)).LongLength;

        try
        {
            using var buffer = new DurableTelemetryBuffer(path, maximumBytes: fileBytes * 6);
            await buffer.PushRecordAsync(capacitySample);
            await buffer.PushRecordAsync(new TelemetryRecord
            {
                DeviceId = 1002,
                ReportId = "meter-1002-report-000",
                RecordedAt = recordedAt,
                TerminalTime = recordedAt,
                PositiveCumulative = 12.5
            });

            var rejected = 0;
            var producers = Enumerable.Range(1, 2).Select(meter => Task.Run(async () =>
            {
                var deviceId = 1000 + meter;
                for (var index = 1; index <= 30; index++)
                {
                    var record = new TelemetryRecord
                    {
                        DeviceId = deviceId,
                        ReportId = $"meter-{deviceId}-report-{index:D3}",
                        RecordedAt = recordedAt + Duration.FromSeconds(index),
                        TerminalTime = recordedAt + Duration.FromSeconds(index),
                        PositiveCumulative = 12.5 + index
                    };
                    try { await buffer.PushRecordAsync(record); }
                    catch (IOException) { Interlocked.Increment(ref rejected); }
                }
            }));

            await Task.WhenAll(producers);

            var files = Directory.GetFiles(path, "*.json");
            Assert.InRange(files.Length, 2, 6);
            Assert.True(rejected > 0);
            var accepted = await buffer.PopRecordsAsync(100, CancellationToken.None);
            Assert.Equal(files.Length, accepted.Length);
            Assert.Equal(files.Length, accepted.Select(record => record.ReportId).Distinct().Count());
            Assert.Contains(accepted, record => record.DeviceId == 1001);
            Assert.Contains(accepted, record => record.DeviceId == 1002);
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task StableReportIdDeduplicatesReplayAndSurvivesRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-test-" + Guid.NewGuid());
        var recorded = Instant.FromUtc(2026, 10, 13, 12, 0);
        var original = new TelemetryRecord { DeviceId = 42, ReportId = "stable-report-id", RecordedAt = recorded };
        var replay = new TelemetryRecord { DeviceId = 42, ReportId = "stable-report-id", RecordedAt = recorded + Duration.FromSeconds(1) };
        try
        {
            using (var first = new DurableTelemetryBuffer(path))
            {
                await first.PushRecordAsync(original);
                await first.PushRecordAsync(replay);
            }
            using var reopened = new DurableTelemetryBuffer(path);
            var row = Assert.Single(await reopened.PopRecordsAsync(10, CancellationToken.None));
            Assert.Equal(original.ReportId, row.ReportId);
            Assert.Equal(original.RecordedAt, row.RecordedAt);
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task TelemetrySpoolQuarantinesMalformedRecordAndContinuesWithoutLosingBytes()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-spool-quarantine-" + Guid.NewGuid());
        var recordedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        var corrupt = new TelemetryRecord { DeviceId = 42, ReportId = "corrupt-record", RecordedAt = recordedAt, TerminalTime = recordedAt };
        var valid = new TelemetryRecord { DeviceId = 43, ReportId = "valid-record", RecordedAt = recordedAt, TerminalTime = recordedAt };
        var rawCorruptBytes = System.Text.Encoding.UTF8.GetBytes("{ not valid json");
        try
        {
            string corruptPath;
            using (var initial = new DurableTelemetryBuffer(path))
            {
                await initial.PushRecordAsync(corrupt);
                await initial.PushRecordAsync(valid);
                corruptPath = Directory.GetFiles(path, "*.json").Single(file =>
                    JsonDocument.Parse(File.ReadAllBytes(file)).RootElement.GetProperty("ReportId").GetString() == corrupt.ReportId);
                var validPath = Directory.GetFiles(path, "*.json").Single(file => file != corruptPath);
                await File.WriteAllBytesAsync(corruptPath, rawCorruptBytes);
                File.SetCreationTimeUtc(corruptPath, DateTime.UnixEpoch.AddHours(1));
                File.SetCreationTimeUtc(validPath, DateTime.UnixEpoch.AddHours(2));
            }

            using (var recovered = new DurableTelemetryBuffer(path))
            {
                var restored = Assert.Single(await recovered.PopRecordsAsync(10, CancellationToken.None));
                Assert.Equal(valid.ReportId, restored.ReportId);
                await recovered.AcknowledgeAsync([restored], CancellationToken.None);
            }

            var quarantined = Assert.Single(Directory.GetFiles(Path.Combine(path, "quarantine"), "*.json"));
            Assert.Equal(rawCorruptBytes, await File.ReadAllBytesAsync(quarantined));
            Assert.Empty(Directory.GetFiles(path, "*.json"));
            using var restarted = new DurableTelemetryBuffer(path);
            Assert.Single(Directory.GetFiles(Path.Combine(path, "quarantine"), "*.json"));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task DurableB064ReportIsRestoredAfterRestartAndRemovedOnlyAfterAcknowledgement()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-spool-test-" + Guid.NewGuid());
        var receivedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        var report = new DurableTelemetryReport(42, 0xB064, "stable-identification-report",
            Convert.FromHexString("000000000001"), receivedAt, receivedAt - Duration.FromSeconds(1));
        try
        {
            using (var first = new DurableTelemetryReportBuffer(path, 1024 * 1024))
                await first.PushReportAsync(report);

            using (var reopened = new DurableTelemetryReportBuffer(path, 1024 * 1024))
            {
                var recovered = Assert.Single(await reopened.PopReportsAsync(10, CancellationToken.None));
                Assert.Equal(report.DeviceId, recovered.DeviceId);
                Assert.Equal(report.ObjectId, recovered.ObjectId);
                Assert.Equal(report.ReportId, recovered.ReportId);
                Assert.Equal(report.Payload, recovered.Payload);
                Assert.Equal(report.ReceivedAt, recovered.ReceivedAt);
                Assert.Equal(report.TerminalTime, recovered.TerminalTime);
                await reopened.AcknowledgeAsync([recovered], CancellationToken.None);
            }

            using var empty = new DurableTelemetryReportBuffer(path, 1024 * 1024);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => empty.PopReportsAsync(1, cancellation.Token));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task DurableReportSpoolQuarantinesMalformedReportAndContinuesWithoutLosingBytes()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-spool-quarantine-" + Guid.NewGuid());
        var receivedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        var corrupt = new DurableTelemetryReport(42, 0xB05C, "corrupt-report", [1, 2, 3], receivedAt, null);
        var valid = new DurableTelemetryReport(43, 0xB05C, "valid-report", [4, 5, 6], receivedAt, null);
        var rawCorruptBytes = System.Text.Encoding.UTF8.GetBytes("{ not valid json");
        try
        {
            string corruptPath;
            using (var initial = new DurableTelemetryReportBuffer(path, 1024 * 1024))
            {
                await initial.PushReportAsync(corrupt);
                await initial.PushReportAsync(valid);
                corruptPath = Directory.GetFiles(path, "*.json").Single(file =>
                    JsonDocument.Parse(File.ReadAllBytes(file)).RootElement.GetProperty("ReportId").GetString() == corrupt.ReportId);
                var validPath = Directory.GetFiles(path, "*.json").Single(file => file != corruptPath);
                await File.WriteAllBytesAsync(corruptPath, rawCorruptBytes);
                File.SetCreationTimeUtc(corruptPath, DateTime.UnixEpoch.AddHours(1));
                File.SetCreationTimeUtc(validPath, DateTime.UnixEpoch.AddHours(2));
            }

            using (var recovered = new DurableTelemetryReportBuffer(path, 1024 * 1024))
            {
                var restored = Assert.Single(await recovered.PopReportsAsync(10, CancellationToken.None));
                Assert.Equal(valid.ReportId, restored.ReportId);
                await recovered.AcknowledgeAsync([restored], CancellationToken.None);
            }

            var quarantined = Assert.Single(Directory.GetFiles(Path.Combine(path, "quarantine"), "*.json"));
            Assert.Equal(rawCorruptBytes, await File.ReadAllBytesAsync(quarantined));
            Assert.Empty(Directory.GetFiles(path, "*.json"));
            using var restarted = new DurableTelemetryReportBuffer(path, 1024 * 1024);
            Assert.Single(Directory.GetFiles(Path.Combine(path, "quarantine"), "*.json"));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task DurableReportIdCollisionWithDifferentPayloadIsRejected()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-spool-test-" + Guid.NewGuid());
        var receivedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        try
        {
            using var buffer = new DurableTelemetryReportBuffer(path, 1024 * 1024);
            await buffer.PushReportAsync(new DurableTelemetryReport(42, 0xB05C,
                "same-report-id", [1, 2, 3], receivedAt, null));
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await buffer.PushReportAsync(new DurableTelemetryReport(42, 0xB05C,
                    "same-report-id", [3, 2, 1], receivedAt, null)));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task DurableReportCapacityFailureDoesNotCreateAcceptedSpoolFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-spool-test-" + Guid.NewGuid());
        try
        {
            using var buffer = new DurableTelemetryReportBuffer(path, 1);
            var report = new DurableTelemetryReport(42, 0xB05C, "too-large-report",
                new byte[10], Instant.FromUtc(2026, 10, 14, 12, 0), null);
            await Assert.ThrowsAsync<IOException>(async () => await buffer.PushReportAsync(report));
            Assert.Empty(Directory.GetFiles(path, "*.json"));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task SpoolCapacityIsRebuiltAfterRestartAndFreedAfterAcknowledgement()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-spool-test-" + Guid.NewGuid());
        var receivedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        var first = new DurableTelemetryReport(42, 0xB05C, "first-report-id",
            new byte[10], receivedAt, null);
        var second = first with { ReportId = "other-report-id" };
        try
        {
            long maximumBytes;
            using (var initial = new DurableTelemetryReportBuffer(path, 1024 * 1024))
            {
                await initial.PushReportAsync(first);
                maximumBytes = new FileInfo(Directory.GetFiles(path, "*.json").Single()).Length;
            }

            using var restarted = new DurableTelemetryReportBuffer(path, maximumBytes);
            await Assert.ThrowsAsync<IOException>(async () => await restarted.PushReportAsync(second));
            var queued = Assert.Single(await restarted.PopReportsAsync(10, CancellationToken.None));
            await restarted.AcknowledgeAsync([queued], CancellationToken.None);
            await restarted.PushReportAsync(second);
            Assert.Single(Directory.GetFiles(path, "*.json"));
        }
        finally { Directory.Delete(path, true); }
    }

    [Fact]
    public async Task ReportSpoolStartupIndexReturnsFilesInOldestFirstOrder()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-order-test-" + Guid.NewGuid());
        var older = new DurableTelemetryReport(42, 0xB05C, "older-report", new byte[10],
            Instant.FromUtc(2026, 10, 14, 12, 0), null);
        var newer = older with { ReportId = "newer-report" };
        try
        {
            using (var initial = new DurableTelemetryReportBuffer(path, 1024 * 1024))
            {
                await initial.PushReportAsync(newer);
                await initial.PushReportAsync(older);
            }

            var reportPaths = Directory.GetFiles(path, "*.json");
            foreach (var file in reportPaths)
            {
                using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(file));
                var id = document.RootElement.GetProperty("ReportId").GetString();
                File.SetCreationTimeUtc(file, id == "older-report"
                    ? DateTime.UnixEpoch.AddHours(1)
                    : DateTime.UnixEpoch.AddHours(2));
            }

            using var restarted = new DurableTelemetryReportBuffer(path, 1024 * 1024);
            var recovered = await restarted.PopReportsAsync(10, CancellationToken.None);
            Assert.Equal(["older-report", "newer-report"], recovered.Select(report => report.ReportId));
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [Fact]
    public async Task DispatcherPersistsDurableReportsBeforeReturningContinueResponse()
    {
        var reportsPath = Path.Combine(Path.GetTempPath(), "mdm-report-dispatch-test-" + Guid.NewGuid());
        var telemetryPath = Path.Combine(Path.GetTempPath(), "mdm-telemetry-dispatch-test-" + Guid.NewGuid());
        const string serial = "durable-report-dispatch-test";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);

        try
        {
            using var reportBuffer = new DurableTelemetryReportBuffer(reportsPath, 1024 * 1024);
            using var telemetryBuffer = new DurableTelemetryBuffer(telemetryPath, 1024 * 1024);
            using var services = new ServiceCollection()
                .AddSingleton<IDeviceRegistry>(new DispatchDeviceRegistry())
                .BuildServiceProvider();
            var dispatcher = new FrameDispatcher(
                NullLogger<FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService("676F6C64636172643030323530323533")),
                sessions,
                telemetryBuffer,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue(),
                reportBuffer);

            var payload = new byte[34];
            payload[8] = 0x41; // reporting function with continuation requested
            payload[11] = 2;
            payload[12] = 0xB0;
            payload[13] = 0x5C;
            payload[14] = DailyFrozenPayloadParser.PayloadLength;
            payload[19] = 42;
            payload[25] = 0xB0;
            payload[26] = 0x64;
            payload[27] = MeterIdentificationPayloadParser.PayloadLengthB064;
            Convert.FromHexString("000000000001").CopyTo(payload, 28);
            var frame = new MeterFrame(
                ProtocolConstants.TypeTransport, 0, 0, 1, ProtocolConstants.ControlReporting, payload)
            {
                SessionId = sessionId,
                FrameNo = 1
            };
            var context = new ConnectionContext
            {
                MeterId = serial,
                SessionId = sessionId,
                Device = new Device { Id = 42, SerialNumber = serial }
            };

            var response = await dispatcher.DispatchAsync(frame, context);
            Assert.NotNull(response);
            Assert.Equal(response, await dispatcher.DispatchAsync(frame, context));

            var nextMidFrame = new MeterFrame(
                ProtocolConstants.TypeTransport, 0, 0, 2, ProtocolConstants.ControlReporting, payload)
            {
                SessionId = sessionId,
                FrameNo = 2
            };
            Assert.NotNull(await dispatcher.DispatchAsync(nextMidFrame, context));

            var persisted = await reportBuffer.PopReportsAsync(10, CancellationToken.None);
            Assert.Equal(2, persisted.Length);
            Assert.Single(persisted, report => report.ObjectId == 0xB05C);
            Assert.Single(persisted, report => report.ObjectId == 0xB064);
            Assert.All(persisted, report => Assert.Equal(42, report.DeviceId));
            Assert.All(persisted.Where(report => report.ObjectId == 0xB05C), report =>
                Assert.Equal(payload.AsSpan(15, 10).ToArray(), report.Payload));
            Assert.All(persisted.Where(report => report.ObjectId == 0xB064), report =>
                Assert.Equal(Convert.FromHexString("000000000001"), report.Payload));
        }
        finally
        {
            if (Directory.Exists(reportsPath)) Directory.Delete(reportsPath, recursive: true);
            if (Directory.Exists(telemetryPath)) Directory.Delete(telemetryPath, recursive: true);
        }
    }

    [Theory]
    [InlineData(TelemetryParser.LegacyPayloadLength70F2)]
    [InlineData(TelemetryParser.PayloadLength70F2)]
    public async Task DispatcherAcceptsBoth70F2LayoutsAndDoesNotQueueSameReportTwiceWithinSessionAcrossDifferentMids(int objectLength)
    {
        var telemetryPath = Path.Combine(Path.GetTempPath(), "mdm-periodic-report-dedupe-" + Guid.NewGuid());
        const string serial = "periodic-report-dedupe-test";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);

        try
        {
            using var telemetryBuffer = new DurableTelemetryBuffer(telemetryPath, 1024 * 1024);
            using var services = new ServiceCollection()
                .AddSingleton<IDeviceRegistry>(new DispatchDeviceRegistry())
                .BuildServiceProvider();
            var dispatcher = new FrameDispatcher(
                NullLogger<FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService("676F6C64636172643030323530323533")),
                sessions,
                telemetryBuffer,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue());

            var payload = new byte[12 + 3 + objectLength];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload, sessionId);
            payload[8] = 0x41;
            payload[11] = 1;
            payload[12] = 0x70;
            payload[13] = 0xF2;
            payload[14] = (byte)objectLength;
            var report = payload.AsSpan(15, objectLength);
            Convert.FromHexString("240102030405").CopyTo(report);
            if (objectLength == TelemetryParser.LegacyPayloadLength70F2)
            {
                Convert.FromHexString("01020304").CopyTo(report[24..]);
                Convert.FromHexString("01020304").CopyTo(report[28..]);
            }
            else
            {
                Convert.FromHexString("0102030405").CopyTo(report[24..]);
            }

            var context = new ConnectionContext
            {
                MeterId = serial,
                SessionId = sessionId,
                Device = new Device { Id = 42, SerialNumber = serial }
            };
            var first = new MeterFrame(ProtocolConstants.TypeTransport, 0, 0, 1,
                ProtocolConstants.ControlReporting, payload) { SessionId = sessionId, FrameNo = 1 };
            var replay = new MeterFrame(ProtocolConstants.TypeTransport, 0, 0, 2,
                ProtocolConstants.ControlReporting, payload) { SessionId = sessionId, FrameNo = 2 };

            Assert.NotNull(await dispatcher.DispatchAsync(first, context));
            Assert.NotNull(await dispatcher.DispatchAsync(replay, context));
            var records = await telemetryBuffer.PopRecordsAsync(10, CancellationToken.None);
            var record = Assert.Single(records);
            if (objectLength == TelemetryParser.LegacyPayloadLength70F2)
            {
                Assert.Equal((double)0x01020304u, record.RemainingAmount);
                Assert.Null(record.CurrentPeriodAllowedVolumeLiters);
            }
            else
            {
                Assert.Equal((double)0x0102030405L * 10.0, record.CurrentPeriodAllowedVolumeLiters);
            }
        }
        finally
        {
            if (Directory.Exists(telemetryPath)) Directory.Delete(telemetryPath, recursive: true);
        }
    }

    [Fact]
    public async Task DispatcherDoesNotAcknowledgeFrozenReportWhenDurableSpoolIsFull()
    {
        var reportsPath = Path.Combine(Path.GetTempPath(), "mdm-report-full-dispatch-test-" + Guid.NewGuid());
        var telemetryPath = Path.Combine(Path.GetTempPath(), "mdm-telemetry-full-dispatch-test-" + Guid.NewGuid());
        const string serial = "durable-report-full-dispatch-test";
        const string aesKey = "676F6C64636172643030323530323533";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);

        try
        {
            using var reportBuffer = new DurableTelemetryReportBuffer(reportsPath, maximumBytes: 1);
            using var telemetryBuffer = new DurableTelemetryBuffer(telemetryPath, 1024 * 1024);
            using var services = new ServiceCollection()
                .AddSingleton<IDeviceRegistry>(new DispatchDeviceRegistry())
                .BuildServiceProvider();
            var dispatcher = new FrameDispatcher(
                NullLogger<FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService(aesKey)),
                sessions,
                telemetryBuffer,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue(),
                reportBuffer);
            var payload = new byte[25];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload, sessionId);
            payload[8] = 0x41;
            payload[11] = 1;
            payload[12] = 0xB0;
            payload[13] = 0x5C;
            payload[14] = DailyFrozenPayloadParser.PayloadLength;
            payload[19] = 42;
            var frame = new MeterFrame(
                ProtocolConstants.TypeTransport, 0, 0, 1,
                ProtocolConstants.ControlReporting, payload)
            {
                SessionId = sessionId,
                FrameNo = 1
            };
            var context = new ConnectionContext
            {
                MeterId = serial,
                SessionId = sessionId,
                Device = new Device { Id = 42, SerialNumber = serial }
            };
            context.ResetForNewSession(sessionId);

            await Assert.ThrowsAsync<IOException>(() => dispatcher.DispatchAsync(frame, context));

            Assert.Null(context.LastResponse);
            Assert.Empty(Directory.GetFiles(reportsPath, "*.json"));
        }
        finally
        {
            if (Directory.Exists(reportsPath)) Directory.Delete(reportsPath, recursive: true);
            if (Directory.Exists(telemetryPath)) Directory.Delete(telemetryPath, recursive: true);
        }
    }

    [Theory]
    [InlineData(48)]
    [InlineData(51)]
    public async Task DispatcherRejects70F2ObjectWithInvalidPayloadLengthWithoutAcknowledging(int objectLength)
    {
        var telemetryPath = Path.Combine(Path.GetTempPath(), "mdm-invalid-70f2-" + Guid.NewGuid());
        const string serial = "invalid-70f2-dispatch-test";
        const string aesKey = "676F6C64636172643030323530323533";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);

        try
        {
            using var telemetryBuffer = new DurableTelemetryBuffer(telemetryPath, 1024 * 1024);
            using var services = new ServiceCollection()
                .AddSingleton<IDeviceRegistry>(new DispatchDeviceRegistry())
                .BuildServiceProvider();
            var dispatcher = new FrameDispatcher(
                NullLogger<FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService(aesKey)),
                sessions,
                telemetryBuffer,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue());

            // A structurally valid report frame carrying a 70F2 object of the requested invalid length.
            var payload = new byte[12 + 3 + objectLength];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload, sessionId);
            payload[8] = 0x41; // reporting function with continuation requested
            payload[11] = 1;
            payload[12] = 0x70;
            payload[13] = 0xF2;
            payload[14] = (byte)objectLength;
            var frame = new MeterFrame(
                ProtocolConstants.TypeTransport, 0, 0, 1,
                ProtocolConstants.ControlReporting, payload)
            {
                SessionId = sessionId,
                FrameNo = 1
            };
            var context = new ConnectionContext
            {
                MeterId = serial
            };
            context.ResetForNewSession(sessionId);
            context.Device = new Device { Id = 42, SerialNumber = serial };

            await Assert.ThrowsAsync<ArgumentException>(() => dispatcher.DispatchAsync(frame, context));

            Assert.Null(context.LastResponse);
            Assert.Null(context.LastTerminalMid);
            Assert.Empty(Directory.GetFiles(telemetryPath, "*.json"));
            Assert.Equal(ConnectionContext.TransportState.WaitForReporting, context.CurrentState);
        }
        finally
        {
            if (Directory.Exists(telemetryPath)) Directory.Delete(telemetryPath, recursive: true);
        }
    }

    private sealed class DispatchDeviceRegistry : IDeviceRegistry
    {
        public Task<Device?> GetDeviceAsync(string meterId) => Task.FromResult<Device?>(null);
        public Task UpdateDeviceAtivityAsync(Device device) => Task.CompletedTask;
    }
}
