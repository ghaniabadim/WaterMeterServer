namespace WaterMeterServer.Domain.Entities;

public sealed class ApiUserTenant
{
    public long ApiUserId { get; set; }
    public ApiUser ApiUser { get; set; } = null!;
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
}
