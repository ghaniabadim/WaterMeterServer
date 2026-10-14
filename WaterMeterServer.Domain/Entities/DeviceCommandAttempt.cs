using NodaTime;

namespace WaterMeterServer.Domain.Entities;

public sealed class DeviceCommandAttempt
{
    public long Id { get; set; }
    public long DeviceCommandLogId { get; set; }
    public DeviceCommandLog DeviceCommandLog { get; set; } = null!;
    public int AttemptNumber { get; set; }
    public long SessionId { get; set; }
    public ushort SequenceNumber { get; set; }
    public Instant PreparedAt { get; set; }
    public Instant? SentAt { get; set; }
    public string Outcome { get; set; } = "Prepared";
    public string? Error { get; set; }
}
