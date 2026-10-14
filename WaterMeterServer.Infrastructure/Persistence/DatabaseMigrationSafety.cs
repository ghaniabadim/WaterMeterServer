using Microsoft.EntityFrameworkCore;

namespace WaterMeterServer.Infrastructure.Persistence;

public static class DatabaseMigrationSafety
{
    public const string InitialMigrationId = "20261013171107_InitialSchema";

    public static async Task EnsureInitialMigrationCanRunAsync(
        WaterMeterDbContext db,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere)
            await connection.OpenAsync(cancellationToken);

        try
        {
            bool historyExists;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT to_regclass('\"__EFMigrationsHistory\"') IS NOT NULL;";
                historyExists = (bool)(await command.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Could not inspect EF migration history."));
            }

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT EXISTS (
                        SELECT 1
                        FROM information_schema.tables
                        WHERE table_schema = current_schema()
                          AND table_type = 'BASE TABLE'
                          AND table_name <> '__EFMigrationsHistory'
                    );
                    """;
                var hasApplicationTables = (bool)(await command.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Could not inspect the current database schema."));
                if (!hasApplicationTables)
                    return;

                if (historyExists)
                {
                    command.CommandText = "SELECT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = @migrationId);";
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = "migrationId";
                    parameter.Value = InitialMigrationId;
                    command.Parameters.Add(parameter);
                    var initialMigrationApplied = (bool)(await command.ExecuteScalarAsync(cancellationToken)
                        ?? throw new InvalidOperationException("Could not inspect applied EF migrations."));
                    if (initialMigrationApplied)
                        return;
                }

                throw new InvalidOperationException(
                    $"The database schema already contains application tables but is not marked with EF migration '{InitialMigrationId}'. " +
                    "Refusing to run the initial migration over an existing schema. Review and apply a tested schema transition first.");
            }
        }
        finally
        {
            if (openedHere)
                await connection.CloseAsync();
        }
    }
}
