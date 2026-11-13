namespace WaterMeterServer.Domain.Entities
{
    public enum TenantStatus : byte
    {
        Inactive = 0,
        Active = 1,
        Suspended = 2
    }

    public class Tenant
    {
        public long Id { get; set; }
        public string Name { get; set; } = null!;
        public string Code { get; set; } = null!; // کد اشتراک یا کد شناسایی مالک
        public TenantStatus Status { get; set; }
        public long? ParentId { get; set; }
        public Tenant? Parent { get; set; }
        public ICollection<Tenant> Children { get; set; } = new List<Tenant>();
        public string TimeZone { get; set; } = "Asia/Tehran";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // روابط
        public ICollection<Device> Devices { get; set; } = new List<Device>();
        public ICollection<ApiUser> ApiUsers { get; set; } = new List<ApiUser>();
        public ICollection<OperatingUnit> OperatingUnits { get; set; } = new List<OperatingUnit>();
        public ICollection<Subscriber> Subscribers { get; set; } = new List<Subscriber>();
        public ICollection<Subscription> Subscriptions { get; set; } = new List<Subscription>();
    }
}
