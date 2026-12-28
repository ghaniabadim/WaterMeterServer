using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Npgsql;
using System.Buffers.Binary;
using WaterMeterServer.Application.BackgroundWorkers;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Buffering;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Infrastructure.Stores;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Infrastructure.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PostgresIntegrationCollection
{
    public const string Name = "PostgreSQL migration integration";
}

[Collection(PostgresIntegrationCollection.Name)]
public sealed class PostgresMigrationIntegrationTests
{
    [Fact]
    public async Task Migration_seeds_six_role_definitions()
    {
        await using var db = new WaterMeterDbContext(CreateOptions());
        await db.Database.MigrateAsync();
        var appliedMigrations = await db.Database.GetAppliedMigrationsAsync();
        Assert.Contains("20261113200000_AddSubscriberContactChannels", appliedMigrations);
        Assert.Contains("20261113210000_AddApiUserProfileFields", appliedMigrations);
        var roles = await db.RoleDefinitions.AsNoTracking().OrderBy(x => x.Code).ToListAsync();
        Assert.Equal(new[] { "admin", "customer", "manager-l1", "manager-l2", "support", "technician" },
            roles.Select(x => x.Code).ToArray());
        Assert.True(roles.Single(x => x.Code == "admin").IsProtected);
        Assert.All(roles.Where(x => x.Code != "admin"), role => Assert.False(role.IsProtected));
        Assert.Contains("users.manage", roles.Single(x => x.Code == "admin").Permissions);
        Assert.Contains("roles.manage", roles.Single(x => x.Code == "admin").Permissions);
        Assert.Contains("data.write", roles.Single(x => x.Code == "support").Permissions);
        Assert.Contains("commands.write", roles.Single(x => x.Code == "support").Permissions);
        Assert.Contains("firmware.manage", roles.Single(x => x.Code == "support").Permissions);
        Assert.Contains("commands.read", roles.Single(x => x.Code == "technician").Permissions);
        Assert.DoesNotContain("data.write", roles.Single(x => x.Code == "customer").Permissions);
        Assert.Equal(await db.ApiUsers.CountAsync(),
            await db.ApiUsers.CountAsync(x => x.RoleDefinitionId != null));
    }

    [Fact]
    public void Migration_snapshot_matches_current_model()
    {
        using var db = new WaterMeterDbContext(CreateOptions());
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);
        var snapshotModel = db.GetService<IModelRuntimeInitializer>()
            .Initialize(snapshot.Model, designTime: true);
        var currentModel = db.GetService<IDesignTimeModel>().Model;
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshotModel.GetRelationalModel(), currentModel.GetRelationalModel());
        Assert.True(differences.Count == 0,
            string.Join(Environment.NewLine, differences.Select(operation =>
                $"{operation.GetType().Name}: {string.Join(", ", operation.GetType().GetProperties().Where(property => property.Name is "Table" or "Name" or "ColumnType" or "Schema" or "Columns" or "Column" or "KeyValues" or "Values").Select(property => $"{property.Name}={property.GetValue(operation)}"))}")));
    }

    private sealed class RecordingRetryDelay : IDatabaseRetryDelay
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<TimeSpan> _delays = new();
        private readonly int _requiredCount;
        private readonly TaskCompletionSource _requiredCountReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        public RecordingRetryDelay(int requiredCount) => _requiredCount = requiredCount;

        public TimeSpan[] Delays => _delays.ToArray();
        public Task RequiredCountReached => _requiredCountReached.Task;

        public async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _delays.Enqueue(delay);
            if (Interlocked.Increment(ref _count) >= _requiredCount)
                _requiredCountReached.TrySetResult();
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_DATABASE_CONNECTION_STRING") ??
        "Host=127.0.0.1;Port=55432;Database=mdm_test;Username=mdm_test;Password=mdm_test_only_password";

    private static DbContextOptions<WaterMeterDbContext> CreateOptions()
    {
        var parsed = new NpgsqlConnectionStringBuilder(ConnectionString);
        Assert.Contains(parsed.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(parsed.Host == "127.0.0.1" ? 55432 : 5432, parsed.Port);
        Assert.Equal("mdm_test", parsed.Database);
        Assert.Equal("mdm_test", parsed.Username);
        Assert.Equal("mdm_test_only_password", parsed.Password);

        return new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(ConnectionString, options => options.UseNodaTime())
            .Options;
    }

    [Fact]
    public async Task Migration_creates_expected_tables_foreign_keys_and_column_types()
    {
        await using var db = new WaterMeterDbContext(CreateOptions());
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());

        var applied = await db.Database.GetAppliedMigrationsAsync();
        Assert.Contains(applied, migration => migration.EndsWith("_InitialSchema", StringComparison.Ordinal));

        await db.Database.OpenConnectionAsync();
        var connection = db.Database.GetDbConnection();

        Assert.Equal(30L, await ScalarLong(connection,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE' AND table_name <> '__EFMigrationsHistory'"));
        Assert.Equal(37L, await ScalarLong(connection,
            "SELECT count(*) FROM information_schema.table_constraints WHERE table_schema='public' AND constraint_type='FOREIGN KEY'"));
        Assert.Equal("timestamp with time zone", await ScalarString(connection,
            "SELECT data_type FROM information_schema.columns WHERE table_schema='public' AND table_name='telemetry_records' AND column_name='RecordedAt'"));
        Assert.Equal("double precision", await ScalarString(connection,
            "SELECT data_type FROM information_schema.columns WHERE table_schema='public' AND table_name='daily_water_usages' AND column_name='PositiveUsage'"));
        Assert.Equal("integer", await ScalarString(connection,
            "SELECT data_type FROM information_schema.columns WHERE table_schema='public' AND table_name='device_command_logs' AND column_name='AttemptCount'"));
        Assert.Equal(1L, await ScalarLong(connection,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND table_name='device_command_attempts' AND column_name='SessionId'"));
        Assert.Equal(1L, await ScalarLong(connection,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND table_name='device_command_logs' AND column_name='IdempotencyKey'"));
        Assert.Equal(1L, await ScalarLong(connection,
            "SELECT count(*) FROM pg_indexes WHERE schemaname='public' AND indexname='IX_water_usage_records_ReceivedAt'"));
        Assert.Equal(1L, await ScalarLong(connection,
            "SELECT count(*) FROM pg_indexes WHERE schemaname='public' AND indexname='IX_daily_frozen_logs_ReceivedAt'"));
    }

    [Fact]
    public async Task Migration_safety_allows_empty_schema_and_rejects_unbaselined_legacy_tables()
    {
        var freshSchema = $"migration_fresh_{Guid.NewGuid():N}";
        var legacySchema = $"migration_legacy_{Guid.NewGuid():N}";
        await CreateSchemaAsync(freshSchema);
        await CreateSchemaAsync(legacySchema);

        try
        {
            var freshOptions = CreateSchemaOptions(freshSchema);
            await using (var freshDb = new WaterMeterDbContext(freshOptions))
            {
                await DatabaseMigrationSafety.EnsureInitialMigrationCanRunAsync(freshDb);
                await freshDb.Database.MigrateAsync();
                Assert.Empty(await freshDb.Database.GetPendingMigrationsAsync());
                Assert.Contains(await freshDb.Database.GetAppliedMigrationsAsync(),
                    migration => migration.EndsWith("_InitialSchema", StringComparison.Ordinal));
                await freshDb.Database.OpenConnectionAsync();
                Assert.Equal(30L, await ScalarLong(freshDb.Database.GetDbConnection(),
                    "SELECT count(*) FROM information_schema.tables WHERE table_schema=current_schema() AND table_type='BASE TABLE' AND table_name <> '__EFMigrationsHistory'"));
                await freshDb.Database.CloseConnectionAsync();
                await DatabaseMigrationSafety.EnsureInitialMigrationCanRunAsync(freshDb);
            }

            await using (var legacyDb = new WaterMeterDbContext(CreateSchemaOptions(legacySchema)))
            {
                await DatabaseMigrationSafety.EnsureInitialMigrationCanRunAsync(legacyDb);
                await legacyDb.Database.ExecuteSqlRawAsync("CREATE TABLE devices (\"Id\" bigint PRIMARY KEY);");
                var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    DatabaseMigrationSafety.EnsureInitialMigrationCanRunAsync(legacyDb));
                Assert.Contains(DatabaseMigrationSafety.InitialMigrationId, exception.Message, StringComparison.Ordinal);
                Assert.Contains("Refusing to run the initial migration", exception.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            await DropSchemaAsync(freshSchema);
            await DropSchemaAsync(legacySchema);
        }
    }

    [Fact]
    public async Task Migration_upgrades_initial_schema_and_preserves_legacy_telemetry()
    {
        const string initialMigration = "20261013171107_InitialSchema";
        var schema = $"migration_upgrade_{Guid.NewGuid():N}";
        await CreateSchemaAsync(schema);

        try
        {
            await using var db = new WaterMeterDbContext(CreateSchemaOptions(schema));
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(initialMigration);

            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO devices ("SerialNumber", "Status", "LastSessionId", "IsUpgradePending")
                VALUES ('migration-upgrade-preserved-device', 1, 0, FALSE);

                INSERT INTO telemetry_records (
                    "DeviceId", "RecordedAt", "TerminalTime", "MainVoltage", "BackupVoltage",
                    "SignalStrength", "PositiveCumulative", "ReverseCumulative", "InstantaneousFlow",
                    "RemainingAmount", "PumpRunningTime", "RemainingAllowance", "AdditionalUsage",
                    "MaxDailyTraffic", "AvgDailyFlowRate")
                SELECT "Id", TIMESTAMPTZ '2026-10-14 12:00:00+00', TIMESTAMPTZ '2026-10-14 11:59:00+00',
                    220, 12, 4, 123.456, 0, 1.25, 10, 42, 0, 0, 100, 1
                FROM devices WHERE "SerialNumber" = 'migration-upgrade-preserved-device';
                """);

            await migrator.MigrateAsync();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            await db.Database.OpenConnectionAsync();
            var connection = db.Database.GetDbConnection();
            Assert.Equal(1L, await ScalarLong(connection,
                "SELECT count(*) FROM devices WHERE \"SerialNumber\"='migration-upgrade-preserved-device'"));
            Assert.Equal(1L, await ScalarLong(connection,
                "SELECT count(*) FROM telemetry_records WHERE \"PositiveCumulative\"=123.456 AND \"ReportId\" IS NULL"));
            Assert.Equal(1L, await ScalarLong(connection,
                "SELECT count(*) FROM devices d JOIN device_models m ON m.\"Id\"=d.\"DeviceModelId\" " +
                "WHERE d.\"SerialNumber\"='migration-upgrade-preserved-device' " +
                "AND m.\"Code\"='electromagnetic-generic-v03' AND m.\"ProtocolProfileCode\"='iranian-electromagnetic-v0.3'"));
            Assert.Equal(33L, await ScalarLong(connection,
                "SELECT count(*) FROM device_model_capabilities WHERE \"DeviceModelId\"=1 AND \"Code\" LIKE 'command.%'"));
            Assert.Equal(1L, await ScalarLong(connection,
                "SELECT count(*) FROM device_model_capabilities WHERE \"DeviceModelId\"=1 AND \"Code\"='command.write.0x70DA'"));
            Assert.Equal(0L, await ScalarLong(connection,
                "SELECT count(*) FROM device_model_capabilities WHERE \"DeviceModelId\"=1 AND \"Code\"='command.write.0x70F2'"));
            Assert.Equal(1L, await ScalarLong(connection,
                "SELECT count(*) FROM pg_indexes WHERE schemaname=current_schema() AND indexname='IX_telemetry_records_ReportId'"));
        }
        finally
        {
            await DropSchemaAsync(schema);
        }
    }

    [Fact]
    public async Task Usage_bucket_migration_rebuilds_daily_and_monthly_rows_in_tenant_timezone()
    {
        var schema = $"migration_usage_timezone_{Guid.NewGuid():N}";
        await CreateSchemaAsync(schema);
        try
        {
            await using var db = new WaterMeterDbContext(CreateSchemaOptions(schema));
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261114130000_AddTenantHierarchyAndUserMemberships");
            var tenant = new Tenant
            {
                Name = "Timezone rebuild test", Code = $"timezone-{Guid.NewGuid():N}",
                Status = TenantStatus.Active, TimeZone = "Asia/Tehran"
            };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();

            var deviceSerial = $"timezone-{Guid.NewGuid():N}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO devices ("SerialNumber", "Status", "TenantId", "LastSessionId", "IsUpgradePending", "HasPendingCommands")
                VALUES ({deviceSerial}, {(short)DeviceStatus.Active}, {tenant.Id}, {0L}, {false}, {false});
                """);
            await db.Database.OpenConnectionAsync();
            var deviceId = await ScalarLong(db.Database.GetDbConnection(),
                $"SELECT \"Id\" FROM devices WHERE \"SerialNumber\"='{deviceSerial}'");

            var hourStart = Instant.FromUtc(2026, 10, 31, 21, 0); // 00:30 on Nov 1 in Tehran.
            var laterHourStart = hourStart + Duration.FromMinutes(45);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO telemetry_records
                    ("DeviceId", "RecordedAt", "TerminalTime", "MainVoltage", "BackupVoltage", "SignalStrength",
                     "PositiveCumulative", "ReverseCumulative", "InstantaneousFlow", "RemainingAmount", "PumpRunningTime",
                     "RemainingAllowance", "AdditionalUsage", "MaxDailyTraffic", "AvgDailyFlowRate")
                VALUES
                    ({deviceId}, {hourStart.ToDateTimeUtc()}, {hourStart.ToDateTimeUtc()}, {0d}, {0d}, {0}, {100d}, {4d}, {0d}, {0d}, {0L}, {0d}, {0d}, {0d}, {0d}),
                    ({deviceId}, {laterHourStart.ToDateTimeUtc()}, {laterHourStart.ToDateTimeUtc()}, {0d}, {0d}, {0}, {110d}, {5d}, {0d}, {0d}, {0L}, {0d}, {0d}, {0d}, {0d});
                """);
            db.HourlyWaterUsages.Add(new HourlyWaterUsage
            {
                DeviceId = deviceId, HourStart = hourStart,
                FirstReadingAt = hourStart, LastReadingAt = hourStart + Duration.FromMinutes(45),
                InitialPositiveCumulative = 100, FinalPositiveCumulative = 110,
                InitialReverseCumulative = 4, FinalReverseCumulative = 5,
                PositiveUsage = 10, ReverseUsage = 1, NetUsage = 9, SampleCount = 3
            });
            db.DailyWaterUsages.Add(new DailyWaterUsage
            {
                DeviceId = deviceId, UsageDate = new LocalDate(2026, 10, 31),
                FirstReadingAt = hourStart, LastReadingAt = hourStart + Duration.FromMinutes(45),
                InitialPositiveCumulative = 100, FinalPositiveCumulative = 110,
                InitialReverseCumulative = 4, FinalReverseCumulative = 5,
                PositiveUsage = 10, ReverseUsage = 1, NetUsage = 9, SampleCount = 3
            });
            db.MonthlyWaterUsages.Add(new MonthlyWaterUsage
            {
                DeviceId = deviceId, UsageYear = 2026, UsageMonth = 10,
                FirstReadingAt = hourStart, LastReadingAt = hourStart + Duration.FromMinutes(45),
                InitialPositiveCumulative = 100, FinalPositiveCumulative = 110,
                InitialReverseCumulative = 4, FinalReverseCumulative = 5,
                PositiveUsage = 10, ReverseUsage = 1, NetUsage = 9, SampleCount = 3
            });
            await db.SaveChangesAsync();

            await migrator.MigrateAsync();
            var daily = await db.DailyWaterUsages.SingleAsync(item => item.DeviceId == deviceId);
            var monthly = await db.MonthlyWaterUsages.SingleAsync(item => item.DeviceId == deviceId);
            Assert.Equal(new LocalDate(2026, 11, 1), daily.UsageDate);
            Assert.Equal(2026, monthly.UsageYear);
            Assert.Equal(11, monthly.UsageMonth);
            Assert.Equal(9, daily.NetUsage);
            Assert.Equal(2, daily.SampleCount);
            Assert.Equal(9, monthly.NetUsage);
            Assert.Equal(2, monthly.SampleCount);
        }
        finally
        {
            await DropSchemaAsync(schema);
        }
    }

    [Fact]
    public async Task Unique_tenant_code_migration_stops_on_duplicates_and_succeeds_after_resolution()
    {
        const string beforeUniqueTenantCode = "20261114150000_RebuildUsageBucketsInTenantTimeZone";
        var schema = $"migration_unique_tenant_{Guid.NewGuid():N}";
        var duplicateCode = $"duplicate-{Guid.NewGuid():N}";
        await CreateSchemaAsync(schema);

        try
        {
            await using var db = new WaterMeterDbContext(CreateSchemaOptions(schema));
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(beforeUniqueTenantCode);

            db.Tenants.AddRange(
                new Tenant { Name = "Duplicate tenant one", Code = duplicateCode, Status = TenantStatus.Active },
                new Tenant { Name = "Duplicate tenant two", Code = duplicateCode, Status = TenantStatus.Active });
            await db.SaveChangesAsync();

            var migrationFailure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());
            Assert.Contains("duplicate codes exist", migrationFailure.Message);
            Assert.DoesNotContain("20261114170000_AddUniqueTenantCode",
                await db.Database.GetAppliedMigrationsAsync());

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "Tenants"
                WHERE "Id" = (
                    SELECT MAX("Id") FROM "Tenants" WHERE "Code" = {duplicateCode});
                """);

            await migrator.MigrateAsync();
            Assert.Contains("20261114170000_AddUniqueTenantCode",
                await db.Database.GetAppliedMigrationsAsync());
            await db.Database.OpenConnectionAsync();
            Assert.Equal(1L, await ScalarLong(db.Database.GetDbConnection(),
                "SELECT count(*) FROM pg_indexes WHERE schemaname=current_schema() AND indexname='IX_Tenants_Code' AND indexdef LIKE '%UNIQUE%'"));
        }
        finally
        {
            await DropSchemaAsync(schema);
        }
    }

    [Fact]
    public async Task Telemetry_round_trips_exactly_inside_rollbackable_test_transaction()
    {
        await using var db = new WaterMeterDbContext(CreateOptions());
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();

        var device = new Device
        {
            SerialNumber = $"migration-test-{Guid.NewGuid():N}",
            Status = (short)DeviceStatus.Active
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        var sampleTime = Instant.FromUtc(2026, 10, 13, 12, 0);
        const double preciseValue = 12.3456789012345;
        db.TelemetryRecords.Add(new TelemetryRecord
        {
            DeviceId = device.Id,
            Device = device,
            RecordedAt = sampleTime,
            TerminalTime = sampleTime,
            PositiveCumulative = preciseValue
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var stored = await db.TelemetryRecords.SingleAsync(x => x.DeviceId == device.Id && x.RecordedAt == sampleTime);
        Assert.Equal(preciseValue, stored.PositiveCumulative);

        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Retention_deletes_expired_raw_and_log_rows_in_batches_and_preserves_recent_rows()
    {
        await using var seed = new WaterMeterDbContext(CreateOptions());
        await seed.Database.MigrateAsync();
        var marker = Guid.NewGuid().ToString("N");
        var device = new Device { SerialNumber = $"retention-{marker}", Status = (short)DeviceStatus.Active };
        seed.Devices.Add(device);
        await seed.SaveChangesAsync();

        var now = Instant.FromUtc(2026, 10, 15, 12, 0);
        var expired = now - Duration.FromDays(40);
        var recent = now - Duration.FromDays(10);
        seed.SystemEventLogs.AddRange(
            new SystemEventLog { Category = marker, Message = "old-1", Timestamp = expired.ToDateTimeUtc() },
            new SystemEventLog { Category = marker, Message = "old-2", Timestamp = expired.ToDateTimeUtc().AddSeconds(1) },
            new SystemEventLog { Category = marker, Message = "recent", Timestamp = recent.ToDateTimeUtc() });
        seed.CommunicationLogs.AddRange(
            NewCommunicationLog(marker, expired),
            NewCommunicationLog(marker, expired + Duration.FromSeconds(1)),
            NewCommunicationLog(marker, recent));
        seed.TelemetryRecords.AddRange(
            NewTelemetryRecord(device.Id, expired),
            NewTelemetryRecord(device.Id, expired + Duration.FromSeconds(1)),
            NewTelemetryRecord(device.Id, recent));
        seed.WaterUsageRecords.AddRange(
            NewRawRecord(device.Id, expired),
            NewRawRecord(device.Id, expired + Duration.FromSeconds(1)),
            NewRawRecord(device.Id, recent));
        seed.DailyFrozenLogs.AddRange(
            NewFrozenLog(device.Id, marker, "old-1", expired),
            NewFrozenLog(device.Id, marker, "old-2", expired + Duration.FromSeconds(1)),
            NewFrozenLog(device.Id, marker, "recent", recent));
        seed.AlarmStatusLogs.AddRange(
            NewAlarmLog(device.Id, marker, "old-1", expired),
            NewAlarmLog(device.Id, marker, "old-2", expired + Duration.FromSeconds(1)),
            NewAlarmLog(device.Id, marker, "recent", recent));
        await seed.SaveChangesAsync();

        try
        {
            seed.ChangeTracker.Clear();
            var disabled = await DataRetentionService.RunOnceAsync(seed, new RetentionOptions
            {
                SystemEventLogDays = 30,
                CommunicationLogDays = 30,
                TelemetryRecordDays = 30,
                RawRecordDays = 30,
                DailyFrozenLogDays = 30,
                AlarmStatusLogDays = 30
            }, now, CancellationToken.None);
            Assert.Equal(0, disabled.TotalDeleted);
            Assert.Equal(3, await seed.SystemEventLogs.CountAsync(x => x.Category == marker));

            var zeroPeriods = await DataRetentionService.RunOnceAsync(seed, new RetentionOptions
            {
                Enabled = true,
                BatchSize = 1
            }, now, CancellationToken.None);
            Assert.Equal(0, zeroPeriods.TotalDeleted);

            var result = await DataRetentionService.RunOnceAsync(seed, new RetentionOptions
            {
                Enabled = true,
                BatchSize = 1,
                SystemEventLogDays = 30,
                CommunicationLogDays = 30,
                TelemetryRecordDays = 30,
                RawRecordDays = 30,
                DailyFrozenLogDays = 30,
                AlarmStatusLogDays = 30
            }, now, CancellationToken.None);

            Assert.Equal(2, result.SystemEventLogs);
            Assert.Equal(2, result.CommunicationLogs);
            Assert.Equal(2, result.TelemetryRecords);
            Assert.Equal(2, result.RawRecords);
            Assert.Equal(2, result.DailyFrozenLogs);
            Assert.Equal(2, result.AlarmStatusLogs);
            Assert.Equal(12, result.TotalDeleted);
            Assert.Equal("recent", (await seed.SystemEventLogs.SingleAsync(x => x.Category == marker)).Message);
            Assert.Equal(1, await seed.CommunicationLogs.CountAsync(x => x.ConnectionId == marker));
            Assert.Equal(1, await seed.TelemetryRecords.CountAsync(x => x.DeviceId == device.Id));
            Assert.Equal(1, await seed.WaterUsageRecords.CountAsync(x => x.DeviceId == device.Id));
            Assert.Equal($"{marker}-recent", (await seed.DailyFrozenLogs.SingleAsync(x => x.DeviceId == device.Id)).ReportId);
            Assert.Equal($"{marker}-recent", (await seed.AlarmStatusLogs.SingleAsync(x => x.DeviceId == device.Id)).ReportId);
        }
        finally
        {
            await seed.SystemEventLogs.Where(x => x.Category == marker).ExecuteDeleteAsync();
            await seed.CommunicationLogs.Where(x => x.ConnectionId == marker).ExecuteDeleteAsync();
            await seed.Devices.Where(x => x.Id == device.Id).ExecuteDeleteAsync();
        }
    }

    private static CommunicationLog NewCommunicationLog(string marker, Instant timestamp) => new()
    {
        MeterId = marker,
        ConnectionId = marker,
        Direction = "Inbound",
        RawData = [0x01],
        Timestamp = timestamp.ToDateTimeUtc()
    };

    private static TelemetryRecord NewTelemetryRecord(long deviceId, Instant time) => new()
    {
        DeviceId = deviceId,
        RecordedAt = time,
        TerminalTime = time
    };

    private static WaterUsageRecord NewRawRecord(long deviceId, Instant receivedAt) => new()
    {
        DeviceId = deviceId,
        RecordObjectId = 0xB06B,
        RecordIndex = 0,
        ReceivedAt = receivedAt,
        RawData = [0x01]
    };

    private static DailyFrozenLog NewFrozenLog(long deviceId, string marker, string suffix, Instant receivedAt) => new()
    {
        DeviceId = deviceId,
        ReportId = $"{marker}-{suffix}",
        FrozenAt = receivedAt,
        ReceivedAt = receivedAt
    };

    private static AlarmStatusLog NewAlarmLog(long deviceId, string marker, string suffix, Instant timestamp) => new()
    {
        DeviceId = deviceId,
        ReportId = $"{marker}-{suffix}",
        Timestamp = timestamp,
        LogType = "Event",
        Code = "0x0001"
    };

    [Theory]
    [InlineData(0xB033, 250, true)]
    [InlineData(0xB034, 250, true)]
    [InlineData(0xB035, 97, false)]
    [InlineData(0xB036, 97, false)]
    public async Task DispatcherStoresValidPeriodRecordsAndCompletesRecordCommand(
        int objectId,
        int recordLength,
        bool hasMonth)
    {
        const string aesKey = "676F6C64636172643030323530323533";
        const ushort sequence = 17;
        var serial = $"period-record-{Guid.NewGuid():N}";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);
        var now = Instant.FromUtc(2026, 10, 14, 12, 0);
        long deviceId;
        long commandId;

        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            var command = new DeviceCommandLog
            {
                Device = device,
                FunctionCode = 0x08,
                CommandId = objectId,
                Status = DeviceCommandStatus.Pending,
                AttemptCount = 1,
                SequenceNumber = sequence,
                SentAt = now,
                CreatedAt = now,
                RequestPayload = [0x01]
            };
            seed.Devices.Add(device);
            seed.DeviceCommandLogs.Add(command);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            commandId = command.Id;
            seed.DeviceCommandAttempts.Add(new DeviceCommandAttempt
            {
                DeviceCommandLogId = commandId,
                AttemptNumber = 1,
                SessionId = sessionId,
                SequenceNumber = sequence,
                PreparedAt = now,
                SentAt = now,
                Outcome = "Sent"
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            using var services = new ServiceCollection()
                .AddLogging()
                .AddDbContext<WaterMeterDbContext>(options =>
                    options.UseNpgsql(ConnectionString, npgsql => npgsql.UseNodaTime()))
                .BuildServiceProvider();
            var dispatcher = new WaterMeterServer.Application.Dispatchers.FrameDispatcher(
                NullLogger<WaterMeterServer.Application.Dispatchers.FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService(aesKey)),
                sessions,
                telemetryBuffer: null!,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue());

            byte[] report = new byte[RecordResponseParser.RecordsOffset + recordLength];
            BinaryPrimitives.WriteUInt32BigEndian(report, sessionId);
            BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(6), checked((ushort)(report.Length - 8)));
            report[8] = 0x88;
            BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(9), sequence);
            BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(11), (ushort)objectId);
            report[13] = 1;
            report[RecordResponseParser.RecordsOffset] = 0x24;
            if (hasMonth)
                report[RecordResponseParser.RecordsOffset + 1] = 0x02;
            var valuesOffset = RecordResponseParser.RecordsOffset + (hasMonth ? 2 : 1);
            BinaryPrimitives.WriteUInt64BigEndian(report.AsSpan(valuesOffset), 12345);
            var expectedRawRecord = report.AsSpan(RecordResponseParser.RecordsOffset).ToArray();

            var frame = new MeterFrame(
                WaterMeterServer.Domain.Constants.ProtocolConstants.TypeTransport,
                0,
                0,
                mid: 1,
                control: WaterMeterServer.Domain.Constants.ProtocolConstants.ControlReporting,
                decryptedData: report)
            {
                SessionId = sessionId,
                FrameNo = 1
            };
            var context = new ConnectionContext
            {
                MeterId = serial,
                Device = new Device { Id = deviceId, SerialNumber = serial },
                CurrentState = ConnectionContext.TransportState.SendingCommand,
                SequenceNumber = sequence
            };
            context.ResetForNewSession(sessionId);
            context.Device = new Device { Id = deviceId, SerialNumber = serial };
            context.CurrentState = ConnectionContext.TransportState.SendingCommand;
            context.SequenceNumber = sequence;

            var response = await dispatcher.DispatchAsync(frame, context);
            Assert.NotNull(response);

            await using var verify = new WaterMeterDbContext(CreateOptions());
            var storedCommand = await verify.DeviceCommandLogs.SingleAsync(item => item.Id == commandId);
            Assert.Equal(DeviceCommandStatus.Succeeded, storedCommand.Status);
            Assert.NotNull(storedCommand.ResponsePayload);
            var storedRecord = await verify.WaterUsageRecords.SingleAsync(item => item.DeviceId == deviceId);
            Assert.Equal((ushort)objectId, storedRecord.RecordObjectId);
            Assert.Equal(expectedRawRecord, storedRecord.RawData);
            if (hasMonth)
                Assert.Equal(Instant.FromUtc(2024, 2, 1, 0, 0), storedRecord.RecordTime);
            else
                Assert.Equal(Instant.FromUtc(2024, 1, 1, 0, 0), storedRecord.RecordTime);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(item => item.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.WaterUsageRecords.Where(item => item.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(item => item.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Concurrent_command_status_updates_reject_the_stale_writer()
    {
        long deviceId;
        long commandId;
        var serial = $"concurrency-test-{Guid.NewGuid():N}";

        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            seed.Devices.Add(device);
            var command = new DeviceCommandLog
            {
                Device = device,
                FunctionCode = 0x04,
                CommandId = 0x70F2,
                Status = DeviceCommandStatus.Pending,
                SentAt = Instant.FromUtc(2026, 10, 13, 12, 0),
                CreatedAt = Instant.FromUtc(2026, 10, 13, 11, 59)
            };
            seed.DeviceCommandLogs.Add(command);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            commandId = command.Id;
        }

        try
        {
            await using var responder = new WaterMeterDbContext(CreateOptions());
            await using var timer = new WaterMeterDbContext(CreateOptions());
            var responseSide = await responder.DeviceCommandLogs.SingleAsync(x => x.Id == commandId);
            var timeoutSide = await timer.DeviceCommandLogs.SingleAsync(x => x.Id == commandId);

            timeoutSide.Status = DeviceCommandStatus.Timeout;
            await timer.SaveChangesAsync();

            responseSide.Status = DeviceCommandStatus.Succeeded;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => responder.SaveChangesAsync());
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            var device = await cleanup.Devices.SingleAsync(x => x.Id == deviceId);
            cleanup.Devices.Remove(device);
            await cleanup.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Mismatched_command_response_function_does_not_change_pending_command()
    {
        var serial = $"mismatched-response-{Guid.NewGuid():N}";
        long deviceId;
        long commandId;
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);
        const ushort sequenceNumber = 23;

        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            var command = new DeviceCommandLog
            {
                Device = device,
                FunctionCode = 0x04,
                CommandId = 0x70F2,
                Status = DeviceCommandStatus.Pending,
                AttemptCount = 1,
                SequenceNumber = sequenceNumber,
                SentAt = Instant.FromUtc(2026, 10, 14, 12, 0),
                CreatedAt = Instant.FromUtc(2026, 10, 14, 11, 59)
            };
            seed.Devices.Add(device);
            seed.DeviceCommandLogs.Add(command);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            commandId = command.Id;
            seed.DeviceCommandAttempts.Add(new DeviceCommandAttempt
            {
                DeviceCommandLogId = commandId,
                AttemptNumber = 1,
                SessionId = sessionId,
                SequenceNumber = sequenceNumber,
                PreparedAt = Instant.FromUtc(2026, 10, 14, 12, 0),
                SentAt = Instant.FromUtc(2026, 10, 14, 12, 0),
                Outcome = "Sent"
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            using var services = new ServiceCollection()
                .AddLogging()
                .AddDbContext<WaterMeterDbContext>(options =>
                    options.UseNpgsql(ConnectionString, npgsql => npgsql.UseNodaTime()))
                .BuildServiceProvider();
            var dispatcher = new WaterMeterServer.Application.Dispatchers.FrameDispatcher(
                NullLogger<WaterMeterServer.Application.Dispatchers.FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService("676F6C64636172643030323530323533")),
                sessions,
                telemetryBuffer: null!,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue());

            var data = new byte[12];
            data[8] = 0x85; // write response for a pending read request (0x04)
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(9, 2), sequenceNumber);
            var frame = new MeterFrame(0x04, 0, 0, 1, 0x01, data) { SessionId = sessionId, FrameNo = 1 };
            var context = new ConnectionContext
            {
                MeterId = serial,
                SessionId = sessionId,
                CurrentState = ConnectionContext.TransportState.SendingCommand,
                Device = new Device { Id = deviceId, SerialNumber = serial }
            };

            Assert.Null(await dispatcher.DispatchAsync(frame, context));
            Assert.Equal(ConnectionContext.TransportState.SendingCommand, context.CurrentState);

            await using var verify = new WaterMeterDbContext(CreateOptions());
            var stored = await verify.DeviceCommandLogs.SingleAsync(x => x.Id == commandId);
            Assert.Equal(DeviceCommandStatus.Pending, stored.Status);
            Assert.Null(stored.ResponsePayload);
            Assert.Null(stored.RespondedAt);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(x => x.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(0, DeviceCommandStatus.Succeeded, "Success: Configuration applied to terminal. [Sync] Active Valve State updated to: Valve Closed (Pump Off).")]
    [InlineData(1, DeviceCommandStatus.Failed, "Failed (Code 1): Value out of range limit.")]
    [InlineData(2, DeviceCommandStatus.Failed, "Failed (Code 2): Permission mismatch. This object is restricted or read-only.")]
    public async Task Write_response_maps_documented_terminal_result_to_command_status(
        byte terminalResult,
        DeviceCommandStatus expectedStatus,
        string expectedResult)
    {
        const string aesKey = "676F6C64636172643030323530323533";
        const ushort sequenceNumber = 31;
        var serial = $"write-result-{terminalResult}-{Guid.NewGuid():N}";
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);
        var now = SystemClock.Instance.GetCurrentInstant();
        long deviceId;
        long commandId;

        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            var command = new DeviceCommandLog
            {
                Device = device,
                FunctionCode = 0x05,
                CommandId = 0x70DA,
                Status = DeviceCommandStatus.Pending,
                AttemptCount = 1,
                SequenceNumber = sequenceNumber,
                SentAt = now,
                CreatedAt = now,
                RequestPayload = [0x01]
            };
            seed.Devices.Add(device);
            seed.DeviceCommandLogs.Add(command);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            commandId = command.Id;
            seed.DeviceCommandAttempts.Add(new DeviceCommandAttempt
            {
                DeviceCommandLogId = commandId,
                AttemptNumber = 1,
                SessionId = sessionId,
                SequenceNumber = sequenceNumber,
                PreparedAt = now,
                SentAt = now,
                Outcome = "Sent"
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            using var services = new ServiceCollection()
                .AddLogging()
                .AddDbContext<WaterMeterDbContext>(options =>
                    options.UseNpgsql(ConnectionString, npgsql => npgsql.UseNodaTime()))
                .BuildServiceProvider();
            var dispatcher = new WaterMeterServer.Application.Dispatchers.FrameDispatcher(
                NullLogger<WaterMeterServer.Application.Dispatchers.FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService(aesKey)),
                sessions,
                telemetryBuffer: null!,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue());

            var data = new byte[15];
            BinaryPrimitives.WriteUInt32BigEndian(data, sessionId);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 4);
            data[8] = 0x85;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(9), sequenceNumber);
            data[11] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 0x70DA);
            data[14] = terminalResult;
            var frame = new MeterFrame(0x04, 0, 0, 1, 0x01, data)
            {
                SessionId = sessionId,
                FrameNo = 1
            };
            var context = new ConnectionContext
            {
                MeterId = serial,
                SessionId = sessionId,
                CurrentState = ConnectionContext.TransportState.SendingCommand,
                Device = new Device { Id = deviceId, SerialNumber = serial },
                SequenceNumber = sequenceNumber
            };
            context.ResetForNewSession(sessionId);
            context.Device = new Device { Id = deviceId, SerialNumber = serial };
            context.CurrentState = ConnectionContext.TransportState.SendingCommand;
            context.SequenceNumber = sequenceNumber;

            Assert.NotNull(await dispatcher.DispatchAsync(frame, context));

            await using var verify = new WaterMeterDbContext(CreateOptions());
            var stored = await verify.DeviceCommandLogs.SingleAsync(x => x.Id == commandId);
            Assert.Equal(expectedStatus, stored.Status);
            Assert.Equal(expectedResult, stored.ExecutionResult);
            Assert.NotNull(stored.ResponsePayload);
            Assert.NotNull(stored.RespondedAt);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(x => x.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Late_response_does_not_reopen_or_complete_finalized_command()
    {
        var serial = $"late-response-{Guid.NewGuid():N}";
        long deviceId;
        long commandId;
        var sessions = new SessionManager();
        var sessionId = sessions.GenerateSessionId(serial);
        const ushort sequenceNumber = 29;

        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            var command = new DeviceCommandLog
            {
                Device = device,
                FunctionCode = 0x04,
                CommandId = 0x70F2,
                Status = DeviceCommandStatus.Timeout,
                ExecutionResult = "Timed out",
                AttemptCount = CommandRetryPolicy.MaximumAttempts,
                SequenceNumber = sequenceNumber,
                SentAt = Instant.FromUtc(2026, 10, 14, 12, 0),
                CreatedAt = Instant.FromUtc(2026, 10, 14, 11, 59)
            };
            seed.Devices.Add(device);
            seed.DeviceCommandLogs.Add(command);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            commandId = command.Id;
            var firstAttemptAt = Instant.FromUtc(2026, 10, 14, 12, 0);
            for (var attemptNumber = 1; attemptNumber <= CommandRetryPolicy.MaximumAttempts; attemptNumber++)
            {
                var sentAt = firstAttemptAt + Duration.FromSeconds((attemptNumber - 1) * 30);
                seed.DeviceCommandAttempts.Add(new DeviceCommandAttempt
                {
                    DeviceCommandLogId = commandId,
                    AttemptNumber = attemptNumber,
                    SessionId = sessionId,
                    SequenceNumber = sequenceNumber,
                    PreparedAt = sentAt,
                    SentAt = sentAt,
                    Outcome = "Sent"
                });
            }
            await seed.SaveChangesAsync();
        }

        try
        {
            using var services = new ServiceCollection()
                .AddLogging()
                .AddDbContext<WaterMeterDbContext>(options =>
                    options.UseNpgsql(ConnectionString, npgsql => npgsql.UseNodaTime()))
                .BuildServiceProvider();
            var dispatcher = new WaterMeterServer.Application.Dispatchers.FrameDispatcher(
                NullLogger<WaterMeterServer.Application.Dispatchers.FrameDispatcher>.Instance,
                new ProtocolBuilder(new AesCryptoService("676F6C64636172643030323530323533")),
                sessions,
                telemetryBuffer: null!,
                services.GetRequiredService<IServiceScopeFactory>(),
                new LogQueue());

            var data = new byte[12];
            data[8] = 0x84; // valid positive response for the timed-out read command
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(9, 2), sequenceNumber);
            var frame = new MeterFrame(0x04, 0, 0, 1, 0x01, data) { SessionId = sessionId, FrameNo = 1 };
            var context = new ConnectionContext
            {
                MeterId = serial,
                SessionId = sessionId,
                CurrentState = ConnectionContext.TransportState.SendingCommand,
                Device = new Device { Id = deviceId, SerialNumber = serial }
            };

            Assert.Null(await dispatcher.DispatchAsync(frame, context));
            Assert.Equal(ConnectionContext.TransportState.SendingCommand, context.CurrentState);
            Assert.Equal((ushort)0, context.SequenceNumber);

            await using var verify = new WaterMeterDbContext(CreateOptions());
            var stored = await verify.DeviceCommandLogs.SingleAsync(x => x.Id == commandId);
            Assert.Equal(DeviceCommandStatus.Timeout, stored.Status);
            Assert.Equal(CommandRetryPolicy.MaximumAttempts, stored.AttemptCount);
            Assert.Equal("Timed out", stored.ExecutionResult);
            Assert.Null(stored.ResponsePayload);
            Assert.Null(stored.RespondedAt);
            Assert.Equal(CommandRetryPolicy.MaximumAttempts,
                await verify.DeviceCommandAttempts.CountAsync(x => x.DeviceCommandLogId == commandId));
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(x => x.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Shared_command_submission_persists_pending_log_and_meter_flag_atomically()
    {
        var serial = $"command-submit-{Guid.NewGuid():N}";
        var requesterName = $"command-requester-{Guid.NewGuid():N}";
        long deviceId;
        long requestId;
        long requesterId;
        await using (var db = new WaterMeterDbContext(CreateOptions()))
        {
            await db.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            var requester = new ApiUser
            {
                Username = requesterName,
                NormalizedUsername = requesterName.ToUpperInvariant(),
                PasswordHash = "test-only-hash",
                Role = WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator
            };
            db.Devices.Add(device);
            db.ApiUsers.Add(requester);
            await db.SaveChangesAsync();
            deviceId = device.Id;
            requesterId = requester.Id;

            var service = new WaterMeterServer.Application.Services.CommandSubmissionService(db);
            var result = await service.SubmitAsync(serial, 0x04,
                [new WaterMeterServer.Application.Services.CommandSubmissionItem(0x70F2, Array.Empty<byte>())],
                CancellationToken.None,
                accessScope: new WaterMeterServer.Domain.Models.ApiAccessScope(
                    WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator, null, requesterId));

            Assert.True(result.Found);
            Assert.Equal(serial, result.SerialNumber);
            requestId = Assert.Single(result.RequestIds);
        }

        try
        {
            await using var verify = new WaterMeterDbContext(CreateOptions());
            var meter = await verify.Devices.SingleAsync(x => x.Id == deviceId);
            var request = await verify.DeviceCommandLogs.SingleAsync(x => x.Id == requestId);
            Assert.True(meter.HasPendingCommands);
            Assert.Equal(deviceId, request.DeviceId);
            Assert.Equal((byte)0x04, request.FunctionCode);
            Assert.Equal(0x70F2, request.CommandId);
            Assert.Equal(DeviceCommandStatus.Pending, request.Status);
            Assert.Equal(Array.Empty<byte>(), request.RequestPayload);
            Assert.Equal(requesterName, request.RequestedBy);

            var preparedAt = SystemClock.Instance.GetCurrentInstant();
            request.AttemptCount = 1;
            request.SequenceNumber = 4;
            verify.DeviceCommandAttempts.Add(new DeviceCommandAttempt
            {
                DeviceCommandLogId = request.Id,
                AttemptNumber = 1,
                SessionId = 123456,
                SequenceNumber = 4,
                PreparedAt = preparedAt,
                Outcome = "Prepared"
            });
            await verify.SaveChangesAsync();

            var attempt = await verify.DeviceCommandAttempts.SingleAsync(x => x.DeviceCommandLogId == requestId);
            Assert.Equal(123456, attempt.SessionId);
            Assert.Equal((ushort)4, attempt.SequenceNumber);
            Assert.Equal("Prepared", attempt.Outcome);
            var lateResponseMatch = await verify.DeviceCommandLogs.SingleAsync(x =>
                x.DeviceId == deviceId && x.Status == DeviceCommandStatus.Pending &&
                x.Attempts.Any(a => a.SessionId == 123456 && a.SequenceNumber == 4));
            Assert.Equal(requestId, lateResponseMatch.Id);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(x => x.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            await cleanup.ApiUsers.Where(x => x.Id == requesterId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Command_submission_is_rejected_when_model_does_not_declare_the_capability()
    {
        var serial = $"capability-gate-{Guid.NewGuid():N}";
        var modelCode = $"capability-gate-model-{Guid.NewGuid():N}";
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var model = new DeviceModel
            {
                Code = modelCode,
                Name = "Capability gate test model",
                TechnologyCode = "test",
                ProtocolProfileCode = "test-profile",
                IsActive = true,
                IsProtocolSupported = true
            };
            seed.DeviceModels.Add(model);
            await seed.SaveChangesAsync();
            var device = new Device
            {
                SerialNumber = serial,
                Status = (short)DeviceStatus.Active,
                DeviceModelId = model.Id
            };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            await using var db = new WaterMeterDbContext(CreateOptions());
            var service = new WaterMeterServer.Application.Services.CommandSubmissionService(db);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
                serial, 0x04,
                [new WaterMeterServer.Application.Services.CommandSubmissionItem(0x70F2, Array.Empty<byte>())],
                CancellationToken.None));
            Assert.Contains("command.read.0x70F2", error.Message, StringComparison.Ordinal);
            Assert.Equal(0, await db.DeviceCommandLogs.CountAsync(item => item.DeviceId == deviceId));
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(item => item.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(item => item.Id == deviceId).ExecuteDeleteAsync();
            await cleanup.DeviceModels.Where(item => item.Code == modelCode).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Command_timeout_worker_recovers_prepared_attempts_from_previous_process()
    {
        var serial = $"prepared-recovery-{Guid.NewGuid():N}";
        var preparedAt = SystemClock.Instance.GetCurrentInstant() - Duration.FromHours(1);
        long deviceId;
        long commandId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            var command = new DeviceCommandLog
            {
                Device = device,
                FunctionCode = 0x04,
                CommandId = 0x70F2,
                Status = DeviceCommandStatus.Pending,
                AttemptCount = 1,
                CreatedAt = SystemClock.Instance.GetCurrentInstant(),
                SentAt = Instant.MaxValue
            };
            seed.Devices.Add(device);
            seed.DeviceCommandLogs.Add(command);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            commandId = command.Id;
            seed.DeviceCommandAttempts.Add(new DeviceCommandAttempt
            {
                DeviceCommandLogId = commandId,
                AttemptNumber = 1,
                SessionId = 42,
                SequenceNumber = 7,
                PreparedAt = preparedAt,
                Outcome = "Prepared"
            });
            await seed.SaveChangesAsync();
        }

        using var services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<WaterMeterDbContext>(options =>
                options.UseNpgsql(ConnectionString, npgsql => npgsql.UseNodaTime()))
            .BuildServiceProvider();
        var worker = new CommandTimeoutWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            new SystemEventLogger(services),
            NullLogger<CommandTimeoutWorker>.Instance);
        using var cancellation = new CancellationTokenSource();

        try
        {
            await worker.StartAsync(cancellation.Token);
            var deadline = DateTime.UtcNow.AddSeconds(12);
            string? outcome = null;
            while (DateTime.UtcNow < deadline)
            {
                await using var verify = new WaterMeterDbContext(CreateOptions());
                outcome = await verify.DeviceCommandAttempts
                    .Where(attempt => attempt.DeviceCommandLogId == commandId)
                    .Select(attempt => attempt.Outcome)
                    .SingleAsync();
                if (outcome == "WriteFailedUnknown")
                    break;
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }

            Assert.Equal("WriteFailedUnknown", outcome);
            await using var finalCheck = new WaterMeterDbContext(CreateOptions());
            Assert.Equal(DeviceCommandStatus.Pending,
                await finalCheck.DeviceCommandLogs.Where(command => command.Id == commandId)
                    .Select(command => command.Status).SingleAsync());
            Assert.Equal(Instant.MaxValue,
                await finalCheck.DeviceCommandLogs.Where(command => command.Id == commandId)
                    .Select(command => command.SentAt).SingleAsync());
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(command => command.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(device => device.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Concurrent_command_submissions_with_same_idempotency_key_return_one_request()
    {
        var serial = $"command-idempotency-{Guid.NewGuid():N}";
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial, Status = (short)DeviceStatus.Active };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            var item = new WaterMeterServer.Application.Services.CommandSubmissionItem(0x70DA, [1]);
            await using var firstDb = new WaterMeterDbContext(CreateOptions());
            await using var secondDb = new WaterMeterDbContext(CreateOptions());
            var firstService = new WaterMeterServer.Application.Services.CommandSubmissionService(firstDb);
            var secondService = new WaterMeterServer.Application.Services.CommandSubmissionService(secondDb);
            var submissions = await Task.WhenAll(
                firstService.SubmitAsync(serial, 0x05, [item], CancellationToken.None, "retryable-client-operation"),
                secondService.SubmitAsync(serial, 0x05, [item], CancellationToken.None, "retryable-client-operation"));

            var requestId = Assert.Single(submissions[0].RequestIds);
            Assert.Equal(requestId, Assert.Single(submissions[1].RequestIds));

            await using var replayDb = new WaterMeterDbContext(CreateOptions());
            var replay = await new WaterMeterServer.Application.Services.CommandSubmissionService(replayDb)
                .SubmitAsync(serial, 0x05, [item], CancellationToken.None, "retryable-client-operation");
            Assert.True(replay.Replayed);
            Assert.Equal(requestId, Assert.Single(replay.RequestIds));

            var conflictingReuse = await new WaterMeterServer.Application.Services.CommandSubmissionService(replayDb)
                .SubmitAsync(serial, 0x05,
                    [new WaterMeterServer.Application.Services.CommandSubmissionItem(0x70DA, [2])],
                    CancellationToken.None, "retryable-client-operation");
            Assert.True(conflictingReuse.IdempotencyConflict);

            Assert.Equal(1, await replayDb.DeviceCommandLogs.CountAsync(x => x.DeviceId == deviceId));
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.DeviceCommandLogs.Where(x => x.DeviceId == deviceId).ExecuteDeleteAsync();
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task ReplayingCommittedTelemetryBatchDoesNotIncreaseAggregates()
    {
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = $"replay-{Guid.NewGuid():N}" };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }
        try
        {
            using var worker = new WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor(
                null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor>.Instance,
                null!, new WaterMeterServer.Application.Services.WaterUsageAggregationService());
            var time = Instant.FromUtc(2026, 10, 13, 12, 0);
            for (var replay = 0; replay < 2; replay++)
            {
                await using var db = new WaterMeterDbContext(CreateOptions());
                var record = new TelemetryRecord { DeviceId = deviceId, ReportId = "same-meter-report",
                    RecordedAt = time + Duration.FromSeconds(replay), TerminalTime = time, PositiveCumulative = 42 };
                await worker.PersistBatchAsync(db, [record, record], CancellationToken.None);
            }
            await using var verify = new WaterMeterDbContext(CreateOptions());
            Assert.Equal(1, await verify.TelemetryRecords.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(1, (await verify.HourlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
            Assert.Equal(1, (await verify.DailyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
            Assert.Equal(1, (await verify.MonthlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Bulk_telemetry_persistence_keeps_legacy_identity_scoped_to_device_and_time()
    {
        long firstDeviceId;
        long secondDeviceId;
        var time = Instant.FromUtc(2026, 10, 13, 12, 0);
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var first = new Device { SerialNumber = $"legacy-a-{Guid.NewGuid():N}" };
            var second = new Device { SerialNumber = $"legacy-b-{Guid.NewGuid():N}" };
            seed.Devices.AddRange(first, second);
            await seed.SaveChangesAsync();
            firstDeviceId = first.Id;
            secondDeviceId = second.Id;
            seed.TelemetryRecords.Add(new TelemetryRecord
            {
                DeviceId = firstDeviceId, ReportId = null, RecordedAt = time,
                TerminalTime = time, PositiveCumulative = 10
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            using var worker = new WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor(
                null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor>.Instance,
                null!, new WaterMeterServer.Application.Services.WaterUsageAggregationService());
            await using (var db = new WaterMeterDbContext(CreateOptions()))
            {
                await worker.PersistBatchAsync(db,
                [
                    new TelemetryRecord { DeviceId = firstDeviceId, ReportId = "new-id-for-legacy-replay",
                        RecordedAt = time, TerminalTime = time, PositiveCumulative = 10 },
                    new TelemetryRecord { DeviceId = secondDeviceId, ReportId = "different-device-same-time",
                        RecordedAt = time, TerminalTime = time, PositiveCumulative = 20 }
                ], CancellationToken.None);
            }

            await using var verify = new WaterMeterDbContext(CreateOptions());
            Assert.Equal(1, await verify.TelemetryRecords.CountAsync(x => x.DeviceId == firstDeviceId));
            Assert.Equal(1, await verify.TelemetryRecords.CountAsync(x => x.DeviceId == secondDeviceId));
            Assert.Equal(0, await verify.HourlyWaterUsages.CountAsync(x => x.DeviceId == firstDeviceId));
            Assert.Equal(1, (await verify.HourlyWaterUsages.SingleAsync(x => x.DeviceId == secondDeviceId)).SampleCount);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == firstDeviceId || x.Id == secondDeviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Out_of_order_reports_and_skewed_terminal_clock_aggregate_by_server_receive_time()
    {
        var serial = $"out-of-order-{Guid.NewGuid():N}";
        long deviceId, tenantId;
        string tenantCode = $"out-of-order-zone-{Guid.NewGuid():N}";
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "Out of order timezone test", Code = tenantCode,
                Status = TenantStatus.Active, TimeZone = "Asia/Tehran"
            };
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            tenantId = tenant.Id;
            var device = new Device { SerialNumber = serial, TenantId = tenantId };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            var receivedAt = Instant.FromUtc(2026, 10, 31, 22, 0);
            var implausibleTerminalTimes = new[]
            {
                Instant.FromUtc(2020, 1, 1, 0, 0),
                Instant.FromUtc(2040, 1, 1, 0, 0),
                Instant.FromUtc(2010, 1, 1, 0, 0)
            };
            var records = new[]
            {
                new TelemetryRecord
                {
                    DeviceId = deviceId, ReportId = Guid.NewGuid().ToString("N"),
                    RecordedAt = receivedAt + Duration.FromMinutes(20),
                    TerminalTime = implausibleTerminalTimes[0], PositiveCumulative = 130, ReverseCumulative = 4
                },
                new TelemetryRecord
                {
                    DeviceId = deviceId, ReportId = Guid.NewGuid().ToString("N"),
                    RecordedAt = receivedAt, TerminalTime = implausibleTerminalTimes[1],
                    PositiveCumulative = 100, ReverseCumulative = 1
                },
                new TelemetryRecord
                {
                    DeviceId = deviceId, ReportId = Guid.NewGuid().ToString("N"),
                    RecordedAt = receivedAt + Duration.FromMinutes(10),
                    TerminalTime = implausibleTerminalTimes[2], PositiveCumulative = 115, ReverseCumulative = 2
                }
            };
            using var worker = new TelemetryBatchProcessor(null!, null!,
                NullLogger<TelemetryBatchProcessor>.Instance, null!,
                new WaterMeterServer.Application.Services.WaterUsageAggregationService());
            await using (var db = new WaterMeterDbContext(CreateOptions()))
            {
                // Persist the newest reading first, then deliver older readings in a separate batch.
                await worker.PersistBatchAsync(db, records[..1], CancellationToken.None);
                await worker.PersistBatchAsync(db, records[1..], CancellationToken.None);
            }

            await using var verify = new WaterMeterDbContext(CreateOptions());
            var hourly = await verify.HourlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId);
            var daily = await verify.DailyWaterUsages.SingleAsync(x => x.DeviceId == deviceId);
            var monthly = await verify.MonthlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId);
            Assert.Equal(3, hourly.SampleCount);
            Assert.Equal(receivedAt, hourly.FirstReadingAt);
            Assert.Equal(receivedAt + Duration.FromMinutes(20), hourly.LastReadingAt);
            Assert.Equal(100, hourly.InitialPositiveCumulative);
            Assert.Equal(130, hourly.FinalPositiveCumulative);
            Assert.Equal(30, hourly.PositiveUsage);
            Assert.Equal(1, hourly.InitialReverseCumulative);
            Assert.Equal(4, hourly.FinalReverseCumulative);
            Assert.Equal(3, hourly.ReverseUsage);
            Assert.Equal(3, daily.SampleCount);
            Assert.Equal(3, monthly.SampleCount);
            Assert.Equal(new LocalDate(2026, 11, 1), daily.UsageDate);
            Assert.Equal(2026, monthly.UsageYear);
            Assert.Equal(11, monthly.UsageMonth);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            await cleanup.Tenants.Where(x => x.Id == tenantId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task First_reading_in_new_buckets_uses_previous_persisted_cumulative_reading()
    {
        var serial = $"previous-reading-{Guid.NewGuid():N}";
        long deviceId, tenantId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "Previous cumulative reading test",
                Code = $"previous-reading-{Guid.NewGuid():N}",
                Status = TenantStatus.Active,
                TimeZone = "Asia/Tehran"
            };
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            tenantId = tenant.Id;
            var device = new Device { SerialNumber = serial, TenantId = tenantId };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            using var worker = new TelemetryBatchProcessor(null!, null!,
                NullLogger<TelemetryBatchProcessor>.Instance, null!,
                new WaterMeterServer.Application.Services.WaterUsageAggregationService());
            var previousAt = Instant.FromUtc(2026, 10, 31, 20, 0);
            var currentAt = Instant.FromUtc(2026, 10, 31, 21, 0); // Next local day in UTC+03:30.
            await using (var db = new WaterMeterDbContext(CreateOptions()))
            {
                await worker.PersistBatchAsync(db, new[]
                {
                    new TelemetryRecord
                    {
                        DeviceId = deviceId, ReportId = Guid.NewGuid().ToString("N"),
                        RecordedAt = previousAt, TerminalTime = previousAt,
                        PositiveCumulative = 100, ReverseCumulative = 4
                    }
                }, CancellationToken.None);
                await worker.PersistBatchAsync(db, new[]
                {
                    new TelemetryRecord
                    {
                        DeviceId = deviceId, ReportId = Guid.NewGuid().ToString("N"),
                        RecordedAt = currentAt, TerminalTime = currentAt,
                        PositiveCumulative = 110, ReverseCumulative = 6
                    }
                }, CancellationToken.None);
            }

            await using var verify = new WaterMeterDbContext(CreateOptions());
            var hourly = await verify.HourlyWaterUsages
                .SingleAsync(x => x.DeviceId == deviceId && x.HourStart == Instant.FromUtc(2026, 10, 31, 21, 0));
            var daily = await verify.DailyWaterUsages.SingleAsync(x => x.DeviceId == deviceId &&
                x.UsageDate == new LocalDate(2026, 11, 1));
            var monthly = await verify.MonthlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId &&
                x.UsageYear == 2026 && x.UsageMonth == 11);
            Assert.Equal(100, hourly.InitialPositiveCumulative);
            Assert.Equal(110, hourly.FinalPositiveCumulative);
            Assert.Equal(10, hourly.PositiveUsage);
            Assert.Equal(4, hourly.InitialReverseCumulative);
            Assert.Equal(6, hourly.FinalReverseCumulative);
            Assert.Equal(2, hourly.ReverseUsage);
            Assert.Equal(8, hourly.NetUsage);
            Assert.Equal(new LocalDate(2026, 11, 1), daily.UsageDate);
            Assert.Equal(10, daily.PositiveUsage);
            Assert.Equal(8, daily.NetUsage);
            Assert.Equal(2026, monthly.UsageYear);
            Assert.Equal(11, monthly.UsageMonth);
            Assert.Equal(8, monthly.NetUsage);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            await cleanup.Tenants.Where(x => x.Id == tenantId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Durable_spool_replay_after_commit_before_ack_survives_restart_without_double_aggregation()
    {
        var serial = $"spool-replay-{Guid.NewGuid():N}";
        var spoolPath = Path.Combine(Path.GetTempPath(), $"mdm-spool-replay-{Guid.NewGuid():N}");
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            var time = Instant.FromUtc(2026, 10, 13, 12, 0);
            var record = new TelemetryRecord
            {
                DeviceId = deviceId,
                ReportId = "durable-replay-" + Guid.NewGuid().ToString("N"),
                RecordedAt = time,
                TerminalTime = time,
                PositiveCumulative = 42
            };
            using var worker = new WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor(
                null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor>.Instance,
                null!, new WaterMeterServer.Application.Services.WaterUsageAggregationService());

            // A worker can lease the report while PostgreSQL is unavailable; closing the process must keep the file.
            using (var firstProcess = new DurableTelemetryBuffer(spoolPath))
            {
                await firstProcess.PushRecordAsync(record);
                var leased = await firstProcess.PopRecordsAsync(10, CancellationToken.None);
                Assert.Single(leased);
                var unavailableOptions = new DbContextOptionsBuilder<WaterMeterDbContext>()
                    .UseNpgsql("Host=127.0.0.1;Port=55439;Database=mdm_test;Username=mdm_test;Password=mdm_test_only_password",
                        options => options.UseNodaTime())
                    .Options;
                await using var unavailableDb = new WaterMeterDbContext(unavailableOptions);
                await Assert.ThrowsAsync<NpgsqlException>(() =>
                    worker.PersistBatchAsync(unavailableDb, leased, CancellationToken.None));
            }

            // PostgreSQL returns and the replacement worker commits, then crashes before acknowledging the file.
            using (var recoveringProcess = new DurableTelemetryBuffer(spoolPath))
            {
                var recovered = await recoveringProcess.PopRecordsAsync(10, CancellationToken.None);
                await using var db = new WaterMeterDbContext(CreateOptions());
                await worker.PersistBatchAsync(db, recovered, CancellationToken.None);
            }

            // The next process replays the ambiguous commit, then acknowledges the durable file.
            using (var restartedProcess = new DurableTelemetryBuffer(spoolPath))
            {
                var recovered = await restartedProcess.PopRecordsAsync(10, CancellationToken.None);
                await using var db = new WaterMeterDbContext(CreateOptions());
                Assert.Equal(record.ReportId, Assert.Single(recovered).ReportId);
                await worker.PersistBatchAsync(db, recovered, CancellationToken.None);
                await restartedProcess.AcknowledgeAsync(recovered, CancellationToken.None);
            }

            await using var verify = new WaterMeterDbContext(CreateOptions());
            Assert.Equal(1, await verify.TelemetryRecords.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(1, (await verify.HourlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
            Assert.Equal(1, (await verify.DailyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
            Assert.Equal(1, (await verify.MonthlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
            using var emptySpool = new DurableTelemetryBuffer(spoolPath);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => emptySpool.PopRecordsAsync(1, cancellation.Token));
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            if (Directory.Exists(spoolPath)) Directory.Delete(spoolPath, recursive: true);
        }
    }

    [Fact]
    public async Task Durable_spool_recovers_large_backlog_after_database_outage_and_restart()
    {
        await DropStaleSlowTelemetryArtifactsAsync();
        const int backlogSize = 150;
        const int requiredRetriesDuringOutage = 11;
        var serial = $"spool-backlog-{Guid.NewGuid():N}";
        var spoolPath = Path.Combine(Path.GetTempPath(), $"mdm-spool-backlog-{Guid.NewGuid():N}");
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            var start = Instant.FromUtc(2026, 10, 13, 12, 0);
            // Queue a backlog that remains untouched while the worker experiences repeated DB failures.
            using (var firstProcess = new DurableTelemetryBuffer(spoolPath))
            {
                for (var index = 0; index < backlogSize; index++)
                {
                    var at = start + Duration.FromSeconds(index);
                    await firstProcess.PushRecordAsync(new TelemetryRecord
                    {
                        DeviceId = deviceId,
                        ReportId = $"backlog-{deviceId}-{index:D4}",
                        RecordedAt = at,
                        TerminalTime = at,
                        PositiveCumulative = 1000 + index,
                        ReverseCumulative = 10
                    });
                }
            }

            var unavailableOptions = new DbContextOptionsBuilder<WaterMeterDbContext>()
                .UseNpgsql("Host=127.0.0.1;Port=55439;Database=mdm_test;Username=mdm_test;Password=mdm_test_only_password",
                    options => options.UseNodaTime())
                .Options;
            using var unavailableServices = CreateDbServiceProvider(unavailableOptions);
            var retryDelay = new RecordingRetryDelay(requiredRetriesDuringOutage);
            var retryCount = 0;
            using var listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == "WaterMeterServer.Telemetry" && instrument.Name == "telemetry.db.retry")
                    meterListener.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "telemetry.db.retry" &&
                    measurement > 0)
                    Interlocked.Add(ref retryCount, (int)measurement);
            });
            listener.Start();
            using (var outageBuffer = new DurableTelemetryBuffer(spoolPath))
            using (var outageWorker = new WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor(
                outageBuffer, unavailableServices.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor>.Instance,
                null!, new WaterMeterServer.Application.Services.WaterUsageAggregationService(), retryDelay))
            {
                await outageWorker.StartAsync(CancellationToken.None);
                // Virtual time crosses two minutes of increasing backoff while the DB stays unavailable.
                await retryDelay.RequiredCountReached.WaitAsync(TimeSpan.FromSeconds(30));
                await outageWorker.StopAsync(CancellationToken.None);
            }

            Assert.True(Volatile.Read(ref retryCount) >= requiredRetriesDuringOutage);
            Assert.Equal(Enumerable.Range(1, requiredRetriesDuringOutage)
                .Select(DatabaseRetrySchedule.DelayAfterFailure), retryDelay.Delays.Take(requiredRetriesDuringOutage));
            Assert.True(retryDelay.Delays.Take(requiredRetriesDuringOutage)
                .Aggregate(TimeSpan.Zero, (elapsed, delay) => elapsed + delay) >= TimeSpan.FromMinutes(2));

            await using (var verifyOutage = new WaterMeterDbContext(CreateOptions()))
                Assert.Equal(0, await verifyOutage.TelemetryRecords.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(backlogSize, Directory.GetFiles(spoolPath, "*.json").Length);

            // A replacement worker with a healthy database recovers and acknowledges the full backlog.
            using var recoveredServices = CreateDbServiceProvider(CreateOptions());
            using (var recoveredBuffer = new DurableTelemetryBuffer(spoolPath))
            using (var recoveredWorker = new WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor(
                recoveredBuffer, recoveredServices.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor>.Instance,
                null!, new WaterMeterServer.Application.Services.WaterUsageAggregationService()))
            {
                await recoveredWorker.StartAsync(CancellationToken.None);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (Directory.GetFiles(spoolPath, "*.json").Length != 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);
                Assert.Empty(Directory.GetFiles(spoolPath, "*.json"));
                await recoveredWorker.StopAsync(CancellationToken.None);
            }

            await using (var verify = new WaterMeterDbContext(CreateOptions()))
            {
                Assert.Equal(backlogSize, await verify.TelemetryRecords.CountAsync(x => x.DeviceId == deviceId));
                Assert.Equal(backlogSize, (await verify.HourlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
                Assert.Equal(backlogSize, (await verify.DailyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
                Assert.Equal(backlogSize, (await verify.MonthlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
            }
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            if (Directory.Exists(spoolPath)) Directory.Delete(spoolPath, recursive: true);
        }
    }

    [Fact]
    public async Task Durable_report_spool_recovers_backlog_after_database_outage_and_restart()
    {
        const int backlogSize = 150;
        const int requiredRetriesDuringOutage = 11;
        var serial = $"report-spool-backlog-{Guid.NewGuid():N}";
        var spoolPath = Path.Combine(Path.GetTempPath(), $"mdm-report-spool-backlog-{Guid.NewGuid():N}");
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            var receivedAt = Instant.FromUtc(2026, 10, 15, 12, 0);
            var payload = Convert.FromHexString("000000000001");
            using (var firstProcess = new DurableTelemetryReportBuffer(spoolPath, 16 * 1024 * 1024))
            {
                for (var index = 0; index < backlogSize; index++)
                {
                    var reportId = ReportIdentity.Create(deviceId, 0xB064, payload, receivedAt,
                        sessionId: 100, mid: (byte)(index + 1));
                    await firstProcess.PushReportAsync(new DurableTelemetryReport(
                        deviceId, 0xB064, reportId, payload, receivedAt, null));
                }
            }

            var unavailableOptions = new DbContextOptionsBuilder<WaterMeterDbContext>()
                .UseNpgsql("Host=127.0.0.1;Port=55439;Database=mdm_test;Username=mdm_test;Password=mdm_test_only_password",
                    options => options.UseNodaTime())
                .Options;
            using var unavailableServices = CreateDbServiceProvider(unavailableOptions);
            var retryDelay = new RecordingRetryDelay(requiredRetriesDuringOutage);
            var retryCount = 0;
            using var listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == "WaterMeterServer.TelemetryReports" &&
                    instrument.Name == "telemetry.reports.db.retry")
                    meterListener.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "telemetry.reports.db.retry" &&
                    measurement > 0)
                    Interlocked.Add(ref retryCount, (int)measurement);
            });
            listener.Start();

            using (var outageBuffer = new DurableTelemetryReportBuffer(spoolPath, 16 * 1024 * 1024))
            using (var outageWorker = new DurableTelemetryReportProcessor(
                outageBuffer, unavailableServices.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<DurableTelemetryReportProcessor>.Instance, retryDelay))
            {
                await outageWorker.StartAsync(CancellationToken.None);
                // Virtual time crosses two minutes of increasing backoff while the DB stays unavailable.
                await retryDelay.RequiredCountReached.WaitAsync(TimeSpan.FromSeconds(30));
                await outageWorker.StopAsync(CancellationToken.None);
            }

            Assert.True(Volatile.Read(ref retryCount) >= requiredRetriesDuringOutage);
            Assert.Equal(Enumerable.Range(1, requiredRetriesDuringOutage)
                .Select(DatabaseRetrySchedule.DelayAfterFailure), retryDelay.Delays.Take(requiredRetriesDuringOutage));
            Assert.True(retryDelay.Delays.Take(requiredRetriesDuringOutage)
                .Aggregate(TimeSpan.Zero, (elapsed, delay) => elapsed + delay) >= TimeSpan.FromMinutes(2));

            await using (var verifyOutage = new WaterMeterDbContext(CreateOptions()))
                Assert.Equal(0, await verifyOutage.AlarmStatusLogs.CountAsync(x =>
                    x.DeviceId == deviceId && x.LogType == "IdentificationReport"));
            Assert.Equal(backlogSize, Directory.GetFiles(spoolPath, "*.json").Length);

            using var recoveredServices = CreateDbServiceProvider(CreateOptions());
            using (var recoveredBuffer = new DurableTelemetryReportBuffer(spoolPath, 16 * 1024 * 1024))
            using (var recoveredWorker = new DurableTelemetryReportProcessor(
                recoveredBuffer, recoveredServices.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<DurableTelemetryReportProcessor>.Instance))
            {
                await recoveredWorker.StartAsync(CancellationToken.None);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (Directory.GetFiles(spoolPath, "*.json").Length != 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);
                Assert.Empty(Directory.GetFiles(spoolPath, "*.json"));
                await recoveredWorker.StopAsync(CancellationToken.None);
            }

            await using (var verify = new WaterMeterDbContext(CreateOptions()))
            {
                var identities = await verify.AlarmStatusLogs.AsNoTracking()
                    .Where(x => x.DeviceId == deviceId && x.LogType == "IdentificationReport")
                    .Select(x => new { x.ReportId, x.Description })
                    .ToArrayAsync();
                Assert.Equal(backlogSize, identities.Length);
                Assert.Equal(backlogSize, identities.Select(x => x.ReportId).Distinct().Count());
                Assert.All(identities, identity => Assert.Equal("000000000001", identity.Description));
            }
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            if (Directory.Exists(spoolPath)) Directory.Delete(spoolPath, recursive: true);
        }
    }

    [Fact]
    public async Task Slow_database_timeout_keeps_spooled_record_until_retry_succeeds()
    {
        await DropStaleSlowTelemetryArtifactsAsync();
        var serial = $"slow-db-spool-{Guid.NewGuid():N}";
        var spoolPath = Path.Combine(Path.GetTempPath(), $"mdm-slow-db-spool-{Guid.NewGuid():N}");
        var suffix = Guid.NewGuid().ToString("N");
        var triggerName = $"slow_telemetry_{suffix}";
        var functionName = $"slow_telemetry_fn_{suffix}";
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            await using (var connection = new NpgsqlConnection(ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $$"""
                    CREATE FUNCTION public.{{functionName}}() RETURNS trigger
                    LANGUAGE plpgsql AS $$
                    BEGIN
                        PERFORM pg_sleep(5);
                        RETURN NEW;
                    END;
                    $$;
                    CREATE TRIGGER {{triggerName}} BEFORE INSERT ON public.telemetry_records
                    FOR EACH ROW EXECUTE FUNCTION public.{{functionName}}();
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var at = Instant.FromUtc(2026, 10, 14, 12, 0);
            using var buffer = new DurableTelemetryBuffer(spoolPath);
            await buffer.PushRecordAsync(new TelemetryRecord
            {
                DeviceId = deviceId,
                ReportId = $"slow-db-{deviceId}-{suffix}",
                RecordedAt = at,
                TerminalTime = at,
                PositiveCumulative = 88
            });
            var shortTimeout = new NpgsqlConnectionStringBuilder(ConnectionString) { CommandTimeout = 3 }.ConnectionString;
            var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
                .UseNpgsql(shortTimeout, provider => provider.UseNodaTime())
                .Options;
            using var services = CreateDbServiceProvider(options);
            var retryObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == "WaterMeterServer.Telemetry" && instrument.Name == "telemetry.db.retry")
                    meterListener.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "telemetry.db.retry" && measurement > 0)
                    retryObserved.TrySetResult();
            });
            listener.Start();

            using var worker = new WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor(
                buffer, services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<WaterMeterServer.Application.BackgroundWorkers.TelemetryBatchProcessor>.Instance,
                null!, new WaterMeterServer.Application.Services.WaterUsageAggregationService());
            await worker.StartAsync(CancellationToken.None);
            try
            {
                await retryObserved.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Single(Directory.GetFiles(spoolPath, "*.json"));
                await DropSlowTelemetryTriggerAsync(triggerName, functionName);
                await using (var triggerCheck = new NpgsqlConnection(ConnectionString))
                {
                    await triggerCheck.OpenAsync();
                    await using var command = triggerCheck.CreateCommand();
                    command.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_trigger WHERE tgname = @name AND NOT tgisinternal)";
                    command.Parameters.AddWithValue("name", triggerName);
                    Assert.False((bool)(await command.ExecuteScalarAsync())!);
                }

                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (Directory.GetFiles(spoolPath, "*.json").Length != 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);
                Assert.Empty(Directory.GetFiles(spoolPath, "*.json"));
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                await DropSlowTelemetryTriggerAsync(triggerName, functionName);
            }

            await using var verify = new WaterMeterDbContext(CreateOptions());
            Assert.Equal(1, await verify.TelemetryRecords.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(1, (await verify.HourlyWaterUsages.SingleAsync(x => x.DeviceId == deviceId)).SampleCount);
        }
        finally
        {
            await DropSlowTelemetryTriggerAsync(triggerName, functionName);
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
            if (Directory.Exists(spoolPath)) Directory.Delete(spoolPath, recursive: true);
        }
    }

    [Fact]
    public async Task Telemetry_spools_reject_real_filesystem_full_without_accepting_partial_files()
    {
        const string testMount = "/var/lib/water-meter/disk-full-test";
        Assert.True(Directory.Exists(testMount), "The test-only size-limited tmpfs mount is required.");

        var telemetryPath = Path.Combine(testMount, "telemetry");
        Directory.CreateDirectory(telemetryPath);
        try
        {
            using (var buffer = new DurableTelemetryBuffer(telemetryPath))
            {
                await FillFilesystemAsync(telemetryPath);
                Assert.InRange(new FileInfo(Path.Combine(telemetryPath, "filesystem-filler.bin")).Length,
                    12L * 1024 * 1024, 16L * 1024 * 1024);
                await Assert.ThrowsAsync<IOException>(() => buffer.PushRecordAsync(new TelemetryRecord
                {
                    DeviceId = 9001,
                    ReportId = "filesystem-full-telemetry",
                    RecordedAt = Instant.FromUtc(2026, 10, 15, 12, 0),
                    TerminalTime = Instant.FromUtc(2026, 10, 15, 11, 59),
                    PositiveCumulative = 12.5
                }).AsTask());
                Assert.Empty(Directory.GetFiles(telemetryPath, "*.json"));
                Assert.Empty(Directory.GetFiles(telemetryPath, "*.json.tmp"));
            }
        }
        finally
        {
            if (Directory.Exists(telemetryPath)) Directory.Delete(telemetryPath, recursive: true);
        }

        var reportPath = Path.Combine(testMount, "reports");
        Directory.CreateDirectory(reportPath);
        try
        {
            using (var buffer = new DurableTelemetryReportBuffer(reportPath, 128 * 1024 * 1024))
            {
                await FillFilesystemAsync(reportPath);
                Assert.InRange(new FileInfo(Path.Combine(reportPath, "filesystem-filler.bin")).Length,
                    12L * 1024 * 1024, 16L * 1024 * 1024);
                await Assert.ThrowsAsync<IOException>(() => buffer.PushReportAsync(new DurableTelemetryReport(
                    9001, 0xB05C, "filesystem-full-report", [1, 2, 3, 4],
                    Instant.FromUtc(2026, 10, 15, 12, 0), null)).AsTask());
                Assert.Empty(Directory.GetFiles(reportPath, "*.json"));
                Assert.Empty(Directory.GetFiles(reportPath, "*.json.tmp"));
            }
        }
        finally
        {
            if (Directory.Exists(reportPath)) Directory.Delete(reportPath, recursive: true);
        }
    }

    private static async Task FillFilesystemAsync(string directory)
    {
        var fillerPath = Path.Combine(directory, "filesystem-filler.bin");
        var block = new byte[1024 * 1024];
        long written = 0;
        const long maximumFillBytes = 32L * 1024 * 1024;
        await using var stream = new FileStream(fillerPath, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, block.Length, FileOptions.Asynchronous | FileOptions.WriteThrough);
        var reachedFilesystemLimit = false;
        try
        {
            while (written < maximumFillBytes)
            {
                var nextLength = (int)Math.Min(block.Length, maximumFillBytes - written);
                await stream.WriteAsync(block.AsMemory(0, nextLength));
                written += nextLength;
            }
        }
        catch (IOException) when (written > 0)
        {
            // Expected ENOSPC on the dedicated size-limited test tmpfs.
            reachedFilesystemLimit = true;
        }

        if (!reachedFilesystemLimit)
            throw new InvalidOperationException("The test tmpfs did not reach ENOSPC within the 32 MiB safety cap.");
    }

    [Fact]
    public async Task Durable_alarm_and_frozen_reports_replay_idempotently_after_database_commit()
    {
        var serial = $"report-replay-{Guid.NewGuid():N}";
        long deviceId;
        await using (var seed = new WaterMeterDbContext(CreateOptions()))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = serial };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        try
        {
            var receivedAt = Instant.FromUtc(2026, 10, 14, 12, 0);
            var frozenPayload = new byte[DailyFrozenPayloadParser.PayloadLength];
            frozenPayload[4] = 10;
            var alarmPayload = new byte[] { 0x02, 0x00, 0x08 };
            var clearedAlarmPayload = new byte[] { 0x00, 0x00, 0x00 };
            var identityPayload = Convert.FromHexString("000000000001");
            var eventPayload = new byte[TerminalEventParser.PayloadLength];
            for (var index = 0; index < TerminalEventParser.EventCount; index++)
            {
                var offset = index * TerminalEventParser.EventRecordLength;
                new byte[] { 0x26, 0x10, 0x14, 0x12, 0x00, 0x00 }.CopyTo(eventPayload, offset);
                if (index == 0)
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(eventPayload.AsSpan(offset + 6, 2), 1);
            }

            var reports = new[]
            {
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB05C,
                    ReportIdentity.Create(deviceId, 0xB05C, frozenPayload, receivedAt, sessionId: 100, mid: 1),
                    frozenPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB05C,
                    ReportIdentity.Create(deviceId, 0xB05C, frozenPayload, receivedAt, sessionId: 100, mid: 2),
                    frozenPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB070,
                    ReportIdentity.Create(deviceId, 0xB070, alarmPayload, receivedAt, sessionId: 100, mid: 1),
                    alarmPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB070,
                    ReportIdentity.Create(deviceId, 0xB070, alarmPayload, receivedAt, sessionId: 100, mid: 2),
                    alarmPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB070,
                    ReportIdentity.Create(deviceId, 0xB070, alarmPayload, receivedAt, sessionId: 100, mid: 3),
                    alarmPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB070,
                    ReportIdentity.Create(deviceId, 0xB070, clearedAlarmPayload, receivedAt + Duration.FromMinutes(1), sessionId: 100, mid: 4),
                    clearedAlarmPayload, receivedAt + Duration.FromMinutes(1), receivedAt + Duration.FromMinutes(1)),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB070,
                    ReportIdentity.Create(deviceId, 0xB070, alarmPayload, receivedAt + Duration.FromMinutes(2), sessionId: 100, mid: 5),
                    alarmPayload, receivedAt + Duration.FromMinutes(2), receivedAt + Duration.FromMinutes(2)),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0x70EE,
                    ReportIdentity.Create(deviceId, 0x70EE, eventPayload, receivedAt, sessionId: 100, mid: 1),
                    eventPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0x70EE,
                    ReportIdentity.Create(deviceId, 0x70EE, eventPayload, receivedAt, sessionId: 100, mid: 2),
                    eventPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB064,
                    ReportIdentity.Create(deviceId, 0xB064, identityPayload, receivedAt, sessionId: 100, mid: 1),
                    identityPayload, receivedAt, receivedAt),
                new WaterMeterServer.Domain.Models.DurableTelemetryReport(deviceId, 0xB064,
                    ReportIdentity.Create(deviceId, 0xB064, identityPayload, receivedAt, sessionId: 100, mid: 2),
                    identityPayload, receivedAt, receivedAt)
            };
            var worker = new WaterMeterServer.Application.BackgroundWorkers.DurableTelemetryReportProcessor(
                null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<WaterMeterServer.Application.BackgroundWorkers.DurableTelemetryReportProcessor>.Instance);

            for (var replay = 0; replay < 2; replay++)
            {
                await using var db = new WaterMeterDbContext(CreateOptions());
                await worker.PersistBatchAsync(db, reports, CancellationToken.None);
            }

            await using var verify = new WaterMeterDbContext(CreateOptions());
            Assert.Equal(2, await verify.DailyFrozenLogs.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(2, await verify.DailyFrozenLogs.Where(x => x.DeviceId == deviceId)
                .Select(x => x.ReportId).Distinct().CountAsync());
            Assert.Equal(1, await verify.DeviceDailyFrozenSnapshots.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(15, await verify.AlarmStatusLogs.CountAsync(x => x.DeviceId == deviceId));
            Assert.Equal(2, await verify.AlarmStatusLogs.CountAsync(x => x.DeviceId == deviceId && x.LogType == "IdentificationReport"));
            Assert.Equal(2, await verify.AlarmStatusLogs.Where(x => x.DeviceId == deviceId && x.LogType == "IdentificationReport")
                .Select(x => x.ReportId).Distinct().CountAsync());
            Assert.All(await verify.AlarmStatusLogs.Where(x => x.DeviceId == deviceId && x.LogType == "IdentificationReport").ToArrayAsync(),
                log => Assert.Equal("000000000001", log.Description));
            Assert.Equal(5, await verify.AlarmStatusLogs.CountAsync(x => x.DeviceId == deviceId && x.LogType == "StatusReport"));
            Assert.Equal(5, await verify.AlarmStatusLogs.Where(x => x.DeviceId == deviceId && x.LogType == "StatusReport")
                .Select(x => x.ReportId).Distinct().CountAsync());
            Assert.Equal(6, await verify.AlarmStatusLogs.CountAsync(x => x.DeviceId == deviceId && x.LogType == "Alarm"));
            foreach (var code in new[] { "MeterRemoved", "LowBattery" })
            {
                var transitions = await verify.AlarmStatusLogs.Where(x => x.DeviceId == deviceId &&
                        x.LogType == "Alarm" && x.Code == code)
                    .OrderBy(x => x.Timestamp).Select(x => x.IsActive).ToArrayAsync();
                Assert.Equal(new[] { true, false, true }, transitions);
            }
            Assert.Equal(2, await verify.AlarmStatusLogs.CountAsync(x => x.DeviceId == deviceId && x.LogType == "Event"));
            Assert.Equal(2, await verify.AlarmStatusLogs.Where(x => x.DeviceId == deviceId && x.LogType == "Event")
                .Select(x => x.ReportId).Distinct().CountAsync());
            Assert.True((await verify.DeviceAlarmSnapshots.SingleAsync(x => x.DeviceId == deviceId)).MeterRemoved);
            Assert.True((await verify.DeviceAlarmSnapshots.SingleAsync(x => x.DeviceId == deviceId)).LowBattery);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(CreateOptions());
            await cleanup.Devices.Where(x => x.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    private static async Task<long> ScalarLong(System.Data.Common.DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static ServiceProvider CreateDbServiceProvider(DbContextOptions<WaterMeterDbContext> options)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new WaterMeterDbContext(options));
        return services.BuildServiceProvider();
    }

    private static DbContextOptions<WaterMeterDbContext> CreateSchemaOptions(string schema)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(ConnectionString) { SearchPath = schema }.ConnectionString;
        return new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, provider => provider.UseNodaTime())
            .Options;
    }

    private static async Task CreateSchemaAsync(string schema)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE SCHEMA \"{schema}\";";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropSchemaAsync(string schema)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropStaleSlowTelemetryArtifactsAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DO $cleanup$
            DECLARE artifact RECORD;
            BEGIN
                FOR artifact IN
                    SELECT trigger.tgname, procedure.proname
                    FROM pg_trigger AS trigger
                    JOIN pg_proc AS procedure ON procedure.oid = trigger.tgfoid
                    WHERE trigger.tgrelid = 'public.telemetry_records'::regclass
                      AND trigger.tgname LIKE 'slow_telemetry_%'
                      AND NOT trigger.tgisinternal
                LOOP
                    EXECUTE format('DROP TRIGGER %I ON public.telemetry_records', artifact.tgname);
                    EXECUTE format('DROP FUNCTION IF EXISTS public.%I()', artifact.proname);
                END LOOP;
            END
            $cleanup$;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropSlowTelemetryTriggerAsync(string triggerName, string functionName)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP TRIGGER IF EXISTS {triggerName} ON public.telemetry_records; DROP FUNCTION IF EXISTS public.{functionName}();";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarString(System.Data.Common.DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync())!;
    }
}
