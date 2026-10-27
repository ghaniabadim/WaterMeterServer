namespace WaterMeterServer.Domain.Entities;

/// <summary>
/// A named capability explicitly assigned to a device model. Codes are stable API
/// identifiers; optional values can be added by a later versioned schema if needed.
/// </summary>
public sealed class DeviceModelCapability
{
    public long DeviceModelId { get; set; }
    public DeviceModel DeviceModel { get; set; } = null!;
    public string Code { get; set; } = null!;
}
