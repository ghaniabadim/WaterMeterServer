namespace WaterMeterServer.Domain.Entities;

public sealed class OperatingUnit
{
    public long Id { get; set; }
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public string Name { get; set; } = null!;
    public long? ParentId { get; set; }
    public OperatingUnit? Parent { get; set; }
    public ICollection<OperatingUnit> Children { get; set; } = new List<OperatingUnit>();
    public string? OfficeAddress { get; set; }
    public string? Province { get; set; }
    public string? County { get; set; }
    public string? City { get; set; }
    public string? Phone { get; set; }
    public long? ContactUserId { get; set; }
    public ApiUser? ContactUser { get; set; }
    public string? BoundaryGeoJson { get; set; }
    public bool IsArchived { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<ApiUserOperatingUnit> UserAssignments { get; set; } = new List<ApiUserOperatingUnit>();
    public ICollection<Subscriber> Subscribers { get; set; } = new List<Subscriber>();
    public ICollection<Device> Devices { get; set; } = new List<Device>();
}
