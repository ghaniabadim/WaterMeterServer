namespace WaterMeterServer.Domain.Entities;

public sealed class Subscriber
{
    public long Id { get; set; }
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public long? OperatingUnitId { get; set; }
    public OperatingUnit? OperatingUnit { get; set; }
    public string Name { get; set; } = null!;
    public string? NationalId { get; set; }
    public string? Phone { get; set; }
    public string? LandlinePhone { get; set; }
    public string? MobilePhone { get; set; }
    public string? MessagingPlatform { get; set; }
    public bool MessagingEnabled { get; set; }
    public string? Province { get; set; }
    public string? County { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public bool IsArchived { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<Subscription> Subscriptions { get; set; } = new List<Subscription>();
}
