namespace WaterMeterServer.Domain.Entities;

public sealed class RoleDefinition
{
    public long Id { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public bool IsProtected { get; set; }
    public string[] Permissions { get; set; } = Array.Empty<string>();
    public ICollection<ApiUser> ApiUsers { get; set; } = new List<ApiUser>();
}
