using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WorkerService;

public sealed class DesignTimeWaterMeterDbContextFactory : IDesignTimeDbContextFactory<WaterMeterDbContext>
{
    public WaterMeterDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(
                "Host=127.0.0.1;Port=55432;Database=mdm_test;Username=mdm_test;Password=mdm_test_only_password",
                npgsql => npgsql.UseNodaTime()
                    .MigrationsAssembly("WaterMeterServer.Infrastructure"))
            .Options;

        return new WaterMeterDbContext(options);
    }
}
