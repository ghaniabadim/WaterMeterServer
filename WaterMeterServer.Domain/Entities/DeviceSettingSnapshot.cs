using NodaTime;

namespace WaterMeterServer.Domain.Entities;

public sealed class DeviceSettingSnapshot
{
    public long DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public int CommandId { get; set; }
    public byte[] RawValue { get; set; } = [];
    public string ValueType { get; set; } = null!;
    public string ValueJson { get; set; } = null!;
    public Instant ObservedAt { get; set; }
}
