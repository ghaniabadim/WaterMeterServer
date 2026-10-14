using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

public partial class RepairDeviceCommandAttemptSessionId : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // An earlier local application recorded AddDeviceCommandAttempts without this
        // column. Keep this migration conditional so clean databases remain unchanged.
        migrationBuilder.Sql("""
            ALTER TABLE "device_command_attempts"
                ADD COLUMN IF NOT EXISTS "SessionId" bigint NOT NULL DEFAULT 0;
            ALTER TABLE "device_command_attempts"
                ALTER COLUMN "SessionId" DROP DEFAULT;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // This migration reconciles schema drift and must not erase session history.
    }
}
