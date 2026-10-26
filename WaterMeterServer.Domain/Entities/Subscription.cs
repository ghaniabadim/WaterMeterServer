namespace WaterMeterServer.Domain.Entities;

public sealed class Subscription
{
    public long Id { get; set; }
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public long SubscriberId { get; set; }
    public Subscriber Subscriber { get; set; } = null!;
    public long? OperatingUnitId { get; set; }
    public OperatingUnit? OperatingUnit { get; set; }
    public string AccountNumber { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public bool IsArchived { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<Device> Devices { get; set; } = new List<Device>();
}
