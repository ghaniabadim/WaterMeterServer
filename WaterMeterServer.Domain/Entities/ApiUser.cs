using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Domain.Entities;

public sealed class ApiUser
{
    public long Id { get; set; }
    public string Username { get; set; } = null!;
    public string NormalizedUsername { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;
    public string? FullName { get; set; }
    public string? NationalId { get; set; }
    public string? MobilePhone { get; set; }
    public string? Province { get; set; }
    public string? County { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public ApiRole Role { get; set; }
    public long? RoleDefinitionId { get; set; }
    public RoleDefinition? RoleDefinition { get; set; }
    public long? TenantId { get; set; }
    public Tenant? Tenant { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsPendingReview { get; set; }
    public bool IsArchived { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    public ICollection<ApiUserSession> Sessions { get; set; } = new List<ApiUserSession>();
    public ICollection<ApiUserOperatingUnit> OperatingUnitAssignments { get; set; } = new List<ApiUserOperatingUnit>();
    public ICollection<ApiUserTenant> TenantAssignments { get; set; } = new List<ApiUserTenant>();
}
