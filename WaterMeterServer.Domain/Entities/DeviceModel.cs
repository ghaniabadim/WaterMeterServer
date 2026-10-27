namespace WaterMeterServer.Domain.Entities;

/// <summary>
/// Product model and its technology/protocol identity. Protocol implementation is
/// registered separately; having a row here does not claim a protocol is supported.
/// </summary>
public sealed class DeviceModel
{
    public long Id { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string TechnologyCode { get; set; } = null!;
    public string ProtocolProfileCode { get; set; } = null!;
    public bool IsActive { get; set; }
    public bool IsProtocolSupported { get; set; }

    public ICollection<Device> Devices { get; set; } = new List<Device>();
    public ICollection<DeviceModelCapability> Capabilities { get; set; } = new List<DeviceModelCapability>();
}
