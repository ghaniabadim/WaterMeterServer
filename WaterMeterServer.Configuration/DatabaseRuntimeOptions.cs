using Microsoft.Extensions.Configuration;

namespace WaterMeterServer.Configuration;

public sealed class DatabaseRuntimeOptions
{
    public string ConnectionString { get; }
    public bool ApplyMigrationsOnStartup { get; }

    private DatabaseRuntimeOptions(string connectionString, bool applyMigrationsOnStartup)
    {
        ConnectionString = connectionString;
        ApplyMigrationsOnStartup = applyMigrationsOnStartup;
    }

    public static DatabaseRuntimeOptions Read(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings__DefaultConnection must be configured through a secure deployment secret.");

        return new DatabaseRuntimeOptions(
            connectionString,
            configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"));
    }
}
