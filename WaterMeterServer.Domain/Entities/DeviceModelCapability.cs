namespace WaterMeterServer.Domain.Entities;

/// <summary>
/// A named capability explicitly assigned to a device model. Command capabilities use
/// the stable form command.{read|write|record}.0xNNNN.
/// </summary>
public sealed class DeviceModelCapability
{
    public long DeviceModelId { get; set; }
    public DeviceModel DeviceModel { get; set; } = null!;
    public string Code { get; set; } = null!;
}
