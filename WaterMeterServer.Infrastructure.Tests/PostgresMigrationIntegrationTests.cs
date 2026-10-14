using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PostgresIntegrationCollection
{
    public const string Name = "PostgreSQL migration integration";
}

[Collection(PostgresIntegrationCollection.Name)]
public sealed class PostgresMigrationIntegrationTests
{
    private const string ConnectionString =
        "Host=127.0.0.1;Port=55432;Database=mdm_test;Username=mdm_test;Password=mdm_test_only_password";

    private static DbContextOptions<WaterMeterDbContext> CreateOptions()
    {
        var parsed = new NpgsqlConnectionStringBuilder(ConnectionString);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.Equal(55432, parsed.Port);
        Assert.Equal("mdm_test", parsed.Database);
        Assert.Equal("mdm_test", parsed.Username);

        return new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(ConnectionString, options => options.UseNodaTime())
            .Options;
    }

    [Fact]
    public async Task Migration_creates_expected_tables_foreign_keys_and_column_types()
    {
        await using var db = new WaterMeterDbContext(CreateOptions());
        await db.Database.MigrateAsync();

        var applied = await db.Database.GetAppliedMigrationsAsync();
        Assert.Contains(applied, migration => migration.EndsWith("_InitialSchema", StringComparison.Ordinal));

        await db.Database.OpenConnectionAsync();
        var connection = db.Database.GetDbConnection();

        Assert.Equal(18L, await ScalarLong(connection,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE' AND table_name <> '__EFMigrationsHistory'"));
        Assert.Equal(15L, await ScalarLong(connection,
            "SELECT count(*) FROM information_schema.table_constraints WHERE table_schema='public' AND constraint_type='FOREIGN KEY'"));
        Assert.Equal("timestamp with time zone", await ScalarString(connection,
            "SELECT data_type FROM information_schema.columns WHERE table_schema='public' AND table_name='telemetry_records' AND column_name='RecordedAt'"));
        Assert.Equal("double precision", await ScalarString(connection,
            "SELECT data_type FROM information_schema.columns WHERE table_schema='public' AND table_name='daily_water_usages' AND column_name='PositiveUsage'"));
        Assert.Equal("integer", await ScalarString(connection,
            "SELECT data_type FROM information_schema.columns WHERE table_schema='public' AND table_name='device_command_logs' AND column_name='AttemptCount'"));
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
                var record = new TelemetryRecord { DeviceId = deviceId, RecordedAt = time,
                    TerminalTime = time, PositiveCumulative = 42 };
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

    private static async Task<long> ScalarLong(System.Data.Common.DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<string> ScalarString(System.Data.Common.DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync())!;
    }
}
