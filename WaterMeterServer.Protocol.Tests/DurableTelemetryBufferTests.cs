using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Buffering;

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
    public async Task DurableReportIsRestoredAfterRestartAndRemovedOnlyAfterAcknowledgement()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdm-report-spool-test-" + Guid.NewGuid());
        var receivedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
        var report = new DurableTelemetryReport(42, 0xB05C, "stable-frozen-report",
            [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], receivedAt, receivedAt - Duration.FromSeconds(1));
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
}
