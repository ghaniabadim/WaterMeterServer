namespace WaterMeterServer.Domain.Entities;

public sealed class ApiUserOperatingUnit
{
    public long ApiUserId { get; set; }
    public ApiUser ApiUser { get; set; } = null!;
    public long OperatingUnitId { get; set; }
    public OperatingUnit OperatingUnit { get; set; } = null!;
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
}
