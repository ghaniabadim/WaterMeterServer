using NodaTime;
using WaterMeterServer.Domain.Entities;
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
}
