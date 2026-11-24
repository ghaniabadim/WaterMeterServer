using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Infrastructure.Persistence
{
    public class WaterMeterDbContext : DbContext
    {
        public WaterMeterDbContext(DbContextOptions<WaterMeterDbContext> options) : base(options)
        {
        }

        public DbSet<Device> Devices { get; set; }
        public DbSet<DeviceModel> DeviceModels { get; set; }
        public DbSet<DeviceModelCapability> DeviceModelCapabilities { get; set; }
        public DbSet<TelemetryRecord> TelemetryRecords { get; set; }
        public DbSet<DeviceCommandLog> DeviceCommandLogs { get; set; }
        public DbSet<DeviceCommandAttempt> DeviceCommandAttempts { get; set; }
        public DbSet<DeviceSettingSnapshot> DeviceSettingSnapshots { get; set; }
        public DbSet<DeviceAlarmSnapshot> DeviceAlarmSnapshots { get; set; }
        public DbSet<AlarmStatusLog> AlarmStatusLogs { get; set; }
        public DbSet<DeviceDailyFrozenSnapshot> DeviceDailyFrozenSnapshots { get; set; }
        public DbSet<DailyFrozenLog> DailyFrozenLogs { get; set; }
        public DbSet<Tenant> Tenants { get; set; }
        public DbSet<ApiUser> ApiUsers { get; set; }
        public DbSet<RoleDefinition> RoleDefinitions { get; set; }
        public DbSet<ApiUserSession> ApiUserSessions { get; set; }
        public DbSet<ApiUserOperatingUnit> ApiUserOperatingUnits { get; set; }
        public DbSet<ApiUserTenant> ApiUserTenants { get; set; }
        public DbSet<OperatingUnit> OperatingUnits { get; set; }
        public DbSet<Subscriber> Subscribers { get; set; }
        public DbSet<Subscription> Subscriptions { get; set; }
        public DbSet<FirmwareUpgradeRequest> FirmwareUpgradeRequests { get; set; }
        public DbSet<FirmwareVersion> FirmwareVersions { get; set; }
        public DbSet<FirmwareUpgradeLog> FirmwareUpgradeLogs { get; set; }
        public DbSet<FirmwareChunkLog> FirmwareChunkLogs { get; set; }
        public DbSet<CommunicationLog> CommunicationLogs { get; set; }
        public DbSet<SystemEventLog> SystemEventLogs { get; set; }
        public DbSet<WaterUsageRecord> WaterUsageRecords { get; set; }
        public DbSet<HourlyWaterUsage> HourlyWaterUsages { get; set; }
        public DbSet<DailyWaterUsage> DailyWaterUsages { get; set; }
        public DbSet<MonthlyWaterUsage> MonthlyWaterUsages { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // ۱. پیکربندی دستگاه‌ها
            modelBuilder.Entity<Device>(entity =>
            {
                entity.ToTable("devices");
                entity.HasIndex(x => x.SerialNumber).IsUnique();
                entity.Property(x => x.HasPendingCommands).HasDefaultValue(false);
                entity.Property(x => x.DeviceModelId).HasDefaultValue(1L);
                entity.Property(x => x.CommunicationModuleCode).HasMaxLength(32);
                entity.HasOne(x => x.DeviceModel)
                    .WithMany(x => x.Devices)
                    .HasForeignKey(x => x.DeviceModelId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<DeviceModel>(entity =>
            {
                entity.ToTable("device_models");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Code).HasMaxLength(64).IsRequired();
                entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
                entity.Property(x => x.TechnologyCode).HasMaxLength(64).IsRequired();
                entity.Property(x => x.ProtocolProfileCode).HasMaxLength(96).IsRequired();
                entity.HasIndex(x => x.Code).IsUnique();
                entity.HasIndex(x => new { x.TechnologyCode, x.ProtocolProfileCode, x.IsActive });
                entity.HasData(new DeviceModel
                {
                    Id = 1,
                    Code = "electromagnetic-generic-v03",
                    Name = "Generic electromagnetic meter (V0.3)",
                    TechnologyCode = "electromagnetic",
                    ProtocolProfileCode = "iranian-electromagnetic-v0.3",
                    IsActive = true,
                    IsProtocolSupported = true
                });
            });

            modelBuilder.Entity<DeviceModelCapability>(entity =>
            {
                entity.ToTable("device_model_capabilities");
                entity.HasKey(x => new { x.DeviceModelId, x.Code });
                entity.Property(x => x.Code).HasMaxLength(100).IsRequired();
                entity.HasOne(x => x.DeviceModel)
                    .WithMany(x => x.Capabilities)
                    .HasForeignKey(x => x.DeviceModelId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<RoleDefinition>(entity =>
            {
                entity.ToTable("role_definitions");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Code).HasMaxLength(64).IsRequired();
                entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
                entity.Property(x => x.Permissions).HasColumnType("jsonb").IsRequired();
                entity.HasIndex(x => x.Code).IsUnique();
            });

            modelBuilder.Entity<ApiUser>(entity =>
            {
                entity.ToTable("api_users");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Username).HasMaxLength(64).IsRequired();
                entity.Property(x => x.NormalizedUsername).HasMaxLength(64).IsRequired();
                entity.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
                entity.Property(x => x.FullName).HasMaxLength(200);
                entity.Property(x => x.NationalId).HasMaxLength(32);
                entity.Property(x => x.MobilePhone).HasMaxLength(32);
                entity.Property(x => x.Province).HasMaxLength(100);
                entity.Property(x => x.County).HasMaxLength(100);
                entity.Property(x => x.City).HasMaxLength(100);
                entity.Property(x => x.Address).HasMaxLength(1024);
                entity.Property(x => x.IsPendingReview).HasDefaultValue(false);
                entity.Property(x => x.IsArchived).HasDefaultValue(false);
                entity.Property(x => x.MustChangePassword).HasDefaultValue(false);
                entity.HasIndex(x => new { x.IsArchived, x.IsPendingReview, x.IsActive });
                entity.Property(x => x.Role).HasConversion<int>();
                entity.HasIndex(x => x.RoleDefinitionId);
                entity.HasIndex(x => x.NormalizedUsername).IsUnique();
                entity.HasIndex(x => x.NationalId).HasFilter("\"NationalId\" IS NOT NULL");
                entity.HasIndex(x => x.MobilePhone).HasFilter("\"MobilePhone\" IS NOT NULL");
                entity.HasIndex(x => x.TenantId);
                entity.HasOne(x => x.Tenant)
                    .WithMany(x => x.ApiUsers)
                    .HasForeignKey(x => x.TenantId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.RoleDefinition)
                    .WithMany(x => x.ApiUsers)
                    .HasForeignKey(x => x.RoleDefinitionId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Tenant>(entity =>
            {
                entity.HasIndex(x => x.Code).IsUnique();
                entity.HasIndex(x => x.ParentId);
                entity.HasOne(x => x.Parent).WithMany(x => x.Children)
                    .HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<ApiUserTenant>(entity =>
            {
                entity.ToTable("api_user_tenants");
                entity.HasKey(x => new { x.ApiUserId, x.TenantId });
                entity.HasIndex(x => x.TenantId);
                entity.HasOne(x => x.ApiUser).WithMany(x => x.TenantAssignments)
                    .HasForeignKey(x => x.ApiUserId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.Tenant).WithMany()
                    .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<ApiUserSession>(entity =>
            {
                entity.ToTable("api_user_sessions");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
                entity.HasIndex(x => x.TokenHash).IsUnique();
                entity.HasIndex(x => new { x.UserId, x.RevokedAt, x.ExpiresAt });
                entity.HasOne(x => x.User)
                    .WithMany(x => x.Sessions)
                    .HasForeignKey(x => x.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<ApiUserOperatingUnit>(entity =>
            {
                entity.ToTable("api_user_operating_units");
                entity.HasKey(x => new { x.ApiUserId, x.OperatingUnitId });
                entity.HasIndex(x => x.OperatingUnitId);
                entity.HasOne(x => x.ApiUser)
                    .WithMany(x => x.OperatingUnitAssignments)
                    .HasForeignKey(x => x.ApiUserId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.OperatingUnit)
                    .WithMany(x => x.UserAssignments)
                    .HasForeignKey(x => x.OperatingUnitId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<OperatingUnit>(entity =>
            {
                entity.ToTable("operating_units");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
                entity.Property(x => x.OfficeAddress).HasMaxLength(512);
                entity.Property(x => x.Province).HasMaxLength(100);
                entity.Property(x => x.County).HasMaxLength(100);
                entity.Property(x => x.City).HasMaxLength(100);
                entity.Property(x => x.Phone).HasMaxLength(32);
                entity.Property(x => x.BoundaryGeoJson).HasColumnType("jsonb");
                entity.HasIndex(x => new { x.TenantId, x.ParentId, x.IsArchived });
                entity.HasIndex(x => new { x.TenantId, x.Province, x.City, x.IsArchived });
                entity.HasOne(x => x.Tenant)
                    .WithMany(x => x.OperatingUnits)
                    .HasForeignKey(x => x.TenantId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Parent)
                    .WithMany(x => x.Children)
                    .HasForeignKey(x => x.ParentId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.ContactUser)
                    .WithMany()
                    .HasForeignKey(x => x.ContactUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<Subscriber>(entity =>
            {
                entity.ToTable("subscribers");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
                entity.Property(x => x.NationalId).HasMaxLength(32);
                entity.Property(x => x.Phone).HasMaxLength(32);
                entity.Property(x => x.LandlinePhone).HasMaxLength(32);
                entity.Property(x => x.MobilePhone).HasMaxLength(32);
                entity.Property(x => x.MessagingPlatform).HasMaxLength(64);
                entity.Property(x => x.Province).HasMaxLength(100);
                entity.Property(x => x.County).HasMaxLength(100);
                entity.Property(x => x.City).HasMaxLength(100);
                entity.Property(x => x.Address).HasMaxLength(1024);
                entity.HasIndex(x => new { x.TenantId, x.NationalId })
                    .IsUnique()
                    .HasFilter("\"NationalId\" IS NOT NULL");
                entity.HasIndex(x => new { x.TenantId, x.OperatingUnitId, x.IsArchived });
                entity.HasOne(x => x.Tenant)
                    .WithMany(x => x.Subscribers)
                    .HasForeignKey(x => x.TenantId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.OperatingUnit)
                    .WithMany(x => x.Subscribers)
                    .HasForeignKey(x => x.OperatingUnitId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Subscription>(entity =>
            {
                entity.ToTable("subscriptions");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.AccountNumber).HasMaxLength(64).IsRequired();
                entity.HasIndex(x => new { x.TenantId, x.AccountNumber }).IsUnique();
                entity.HasIndex(x => new { x.SubscriberId, x.IsArchived });
                entity.HasOne(x => x.Tenant)
                    .WithMany(x => x.Subscriptions)
                    .HasForeignKey(x => x.TenantId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Subscriber)
                    .WithMany(x => x.Subscriptions)
                    .HasForeignKey(x => x.SubscriberId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.OperatingUnit)
                    .WithMany()
                    .HasForeignKey(x => x.OperatingUnitId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Device>(entity =>
            {
                entity.Property(x => x.SimPhoneNumber).HasMaxLength(32);
                entity.Property(x => x.SimOperator).HasMaxLength(64);
                entity.Property(x => x.IsArchived).HasDefaultValue(false);
                entity.HasIndex(x => x.IsArchived);
                entity.HasIndex(x => x.SubscriptionId);
                entity.HasIndex(x => new { x.TenantId, x.OperatingUnitId });
                entity.HasOne(x => x.Subscription)
                    .WithMany(x => x.Devices)
                    .HasForeignKey(x => x.SubscriptionId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.OperatingUnit)
                    .WithMany(x => x.Devices)
                    .HasForeignKey(x => x.OperatingUnitId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            // ۲. پیکربندی تلمتری به صورت تاریخی (Time-series)
            modelBuilder.Entity<TelemetryRecord>(entity =>
            {
                entity.ToTable("telemetry_records");
                entity.HasKey(x => new { x.DeviceId, x.RecordedAt });
                entity.Property(x => x.ReportId).HasMaxLength(64);
                entity.HasIndex(x => x.ReportId).IsUnique().HasFilter("\"ReportId\" IS NOT NULL");
                entity.HasIndex(x => x.RecordedAt);
                entity.HasOne(x => x.Device)
                      .WithMany(d => d.TelemetryRecords)
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // ۳. پیکربندی اسنپ‌شات آلارم‌ها (رابطه ۱ به ۱ با دستگاه)
            modelBuilder.Entity<DeviceAlarmSnapshot>(entity =>
            {
                entity.ToTable("device_alarm_snapshots");
                entity.HasKey(x => x.DeviceId);
                entity.HasOne(x => x.Device)
                      .WithOne(d => d.AlarmSnapshot)
                      .HasForeignKey<DeviceAlarmSnapshot>(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // ۴. پیکربندی لاگ تاریخی آلارم‌ها و وقایع
            modelBuilder.Entity<AlarmStatusLog>(entity =>
            {
                entity.ToTable("alarm_status_logs");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ReportId).HasMaxLength(64);
                entity.HasIndex(x => x.ReportId).IsUnique().HasFilter("\"ReportId\" IS NOT NULL");
                entity.HasIndex(x => x.Timestamp);
                entity.HasOne(x => x.Device)
                      .WithMany(d => d.AlarmStatusLogs)
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // ۵. پیکربندی اسنپ‌شات فریز روزانه (رابطه ۱ به ۱ با دستگاه)
            modelBuilder.Entity<DeviceDailyFrozenSnapshot>(entity =>
            {
                entity.ToTable("device_daily_frozen_snapshots");
                entity.HasKey(x => x.DeviceId);
                entity.HasOne(x => x.Device)
                      .WithOne(d => d.DailyFrozenSnapshot)
                      .HasForeignKey<DeviceDailyFrozenSnapshot>(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // ۶. پیکربندی لاگ تاریخی فریز روزانه
            modelBuilder.Entity<DailyFrozenLog>(entity =>
            {
                entity.ToTable("daily_frozen_logs");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ReportId).HasMaxLength(64);
                entity.HasIndex(x => x.ReportId).IsUnique().HasFilter("\"ReportId\" IS NOT NULL");
                entity.HasIndex(x => x.FrozenAt);
                entity.HasIndex(x => x.ReceivedAt);
                entity.HasOne(x => x.Device)
                      .WithMany(d => d.DailyFrozenLogs)
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // سایر ساختارهای پایه فریمورک شما بدون تغییر
            modelBuilder.Entity<CommunicationLog>(entity =>
            {
                entity.ToTable("communication_logs");
                entity.Property(x => x.RawData).HasColumnType("bytea");
                entity.HasIndex(x => x.Timestamp);
                entity.HasIndex(x => new { x.MeterId, x.Timestamp });
                entity.Property(x => x.Result).HasMaxLength(32);
                entity.Property(x => x.ErrorReason).HasMaxLength(512);
            });

            modelBuilder.Entity<SystemEventLog>(entity =>
            {
                entity.ToTable("system_event_logs");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => x.Timestamp);
                entity.HasIndex(x => new { x.Category, x.Level, x.Timestamp });
                entity.Property(x => x.Category).HasMaxLength(64);
                entity.Property(x => x.Message).HasMaxLength(2048);
            });

            modelBuilder.Entity<DeviceCommandLog>(entity =>
            {
                entity.ToTable("device_command_logs");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.AttemptCount).HasDefaultValue(0);
                entity.Property(x => x.Revision)
                    .HasDefaultValue(0)
                    .IsConcurrencyToken();
                entity.Property(x => x.IdempotencyKey).HasMaxLength(67);
                entity.Property(x => x.RequestedBy).HasMaxLength(64);
                entity.HasIndex(x => new { x.DeviceId, x.Status, x.SentAt });
                entity.HasIndex(x => new { x.DeviceId, x.CreatedAt });
                entity.HasIndex(x => new { x.DeviceId, x.IdempotencyKey })
                    .IsUnique()
                    .HasFilter("\"IdempotencyKey\" IS NOT NULL");
                entity.Property(x => x.RequestPayload).HasColumnType("bytea");
                entity.Property(x => x.ResponsePayload).HasColumnType("bytea");
                entity.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<DeviceCommandAttempt>(entity =>
            {
                entity.ToTable("device_command_attempts");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => new { x.DeviceCommandLogId, x.AttemptNumber }).IsUnique();
                entity.HasIndex(x => new { x.SessionId, x.SequenceNumber });
                entity.HasIndex(x => new { x.Outcome, x.PreparedAt });
                entity.Property(x => x.Outcome).HasMaxLength(32);
                entity.Property(x => x.Error).HasMaxLength(1024);
                entity.HasOne(x => x.DeviceCommandLog)
                    .WithMany(x => x.Attempts)
                    .HasForeignKey(x => x.DeviceCommandLogId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<DeviceSettingSnapshot>(entity =>
            {
                entity.ToTable("device_setting_snapshots");
                entity.HasKey(x => new { x.DeviceId, x.CommandId });
                entity.Property(x => x.CommandId).HasColumnType("integer");
                entity.Property(x => x.RawValue).HasColumnType("bytea").IsRequired();
                entity.Property(x => x.ValueType).HasMaxLength(32).IsRequired();
                entity.Property(x => x.ValueJson).HasColumnType("jsonb").IsRequired();
                entity.HasIndex(x => x.ObservedAt);
                entity.HasOne(x => x.Device).WithMany()
                    .HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<FirmwareUpgradeLog>(entity =>
            {
                entity.ToTable("firmware_upgrade_logs");
                entity.HasOne(x => x.FirmwareVersion)
                    .WithMany()
                    .HasForeignKey(x => x.FirmwareVersionId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<FirmwareChunkLog>(entity =>
            {
                entity.ToTable("firmware_chunk_logs");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => new { x.FirmwareUpgradeRequestId, x.Offset });
                entity.Property(x => x.Sha256).HasMaxLength(64);
                entity.HasOne(x => x.FirmwareUpgradeRequest)
                    .WithMany()
                    .HasForeignKey(x => x.FirmwareUpgradeRequestId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.Device)
                    .WithMany()
                    .HasForeignKey(x => x.DeviceId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<FirmwareVersion>(entity =>
            {
                entity.ToTable("firmware_versions");
                entity.Property(x => x.BinaryData).HasColumnType("bytea");
            });

            modelBuilder.Entity<WaterUsageRecord>(entity =>
            {
                entity.ToTable("water_usage_records");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.RawData).HasColumnType("bytea");
                entity.HasIndex(x => new { x.DeviceId, x.RecordObjectId, x.RecordTime });
                entity.HasIndex(x => x.ReceivedAt);
                entity.HasOne(x => x.Device)
                      .WithMany()
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<HourlyWaterUsage>(entity =>
            {
                entity.ToTable("hourly_water_usages");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => new { x.DeviceId, x.HourStart }).IsUnique();
                entity.HasOne(x => x.Device)
                      .WithMany()
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<DailyWaterUsage>(entity =>
            {
                entity.ToTable("daily_water_usages");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => new { x.DeviceId, x.UsageDate }).IsUnique();
                entity.HasOne(x => x.Device)
                      .WithMany()
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<MonthlyWaterUsage>(entity =>
            {
                entity.ToTable("monthly_water_usages");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => new { x.DeviceId, x.UsageYear, x.UsageMonth }).IsUnique();
                entity.HasOne(x => x.Device)
                      .WithMany()
                      .HasForeignKey(x => x.DeviceId)
                      .OnDelete(DeleteBehavior.Cascade);
            });
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            AdvanceCommandRevisions();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            AdvanceCommandRevisions();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        private void AdvanceCommandRevisions()
        {
            foreach (var entry in ChangeTracker.Entries<DeviceCommandLog>()
                         .Where(entry => entry.State == EntityState.Modified))
            {
                entry.Entity.Revision++;
            }
        }
    }
}
