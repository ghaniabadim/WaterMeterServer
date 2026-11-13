using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261113100000_AddCommandAndFirmwarePermissions")]
public sealed class AddCommandAndFirmwarePermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE role_definitions
            SET "Permissions" = '["users.manage","roles.manage","data.read","data.write","meters.manage","subscribers.manage","operating-units.manage","commands.read","commands.write","firmware.manage","audit.read"]'::jsonb
            WHERE "Code" = 'admin'
              AND "Permissions" = '["users.manage","roles.manage","data.read","data.write"]'::jsonb;

            UPDATE role_definitions
            SET "Permissions" = '["data.read","data.write","commands.read","commands.write","firmware.manage"]'::jsonb
            WHERE "Code" = 'support'
              AND "Permissions" = '["data.read","data.write"]'::jsonb;

            UPDATE role_definitions
            SET "Permissions" = '["data.read","data.write","commands.read"]'::jsonb
            WHERE "Code" = 'technician'
              AND "Permissions" = '["data.read","data.write"]'::jsonb;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE role_definitions
            SET "Permissions" = '["users.manage","roles.manage","data.read","data.write"]'::jsonb
            WHERE "Code" = 'admin'
              AND "Permissions" = '["users.manage","roles.manage","data.read","data.write","meters.manage","subscribers.manage","operating-units.manage","commands.read","commands.write","firmware.manage","audit.read"]'::jsonb;
            UPDATE role_definitions
            SET "Permissions" = '["data.read","data.write"]'::jsonb
            WHERE "Code" = 'support'
              AND "Permissions" = '["data.read","data.write","commands.read","commands.write","firmware.manage"]'::jsonb;
            UPDATE role_definitions
            SET "Permissions" = '["data.read","data.write"]'::jsonb
            WHERE "Code" = 'technician'
              AND "Permissions" = '["data.read","data.write","commands.read"]'::jsonb;
            """);
    }
}
