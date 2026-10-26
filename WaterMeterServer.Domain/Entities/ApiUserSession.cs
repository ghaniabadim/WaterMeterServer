namespace WaterMeterServer.Domain.Entities;

public sealed class ApiUserSession
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public ApiUser User { get; set; } = null!;
    public string TokenHash { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
