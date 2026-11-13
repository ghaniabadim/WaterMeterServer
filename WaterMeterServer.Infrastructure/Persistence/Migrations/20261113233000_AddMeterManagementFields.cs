using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261113233000_AddMeterManagementFields")]
public sealed class AddMeterManagementFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("SimPhoneNumber", "devices", "character varying(32)", maxLength: 32, nullable: true);
        migrationBuilder.AddColumn<string>("SimOperator", "devices", "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<double>("MaximumAllowedFlowRate", "devices", "double precision", nullable: true);
        migrationBuilder.AddColumn<bool>("IsArchived", "devices", "boolean", nullable: false, defaultValue: false);
        migrationBuilder.CreateIndex("IX_devices_IsArchived", "devices", "IsArchived");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_devices_IsArchived", "devices");
        migrationBuilder.DropColumn("SimPhoneNumber", "devices");
        migrationBuilder.DropColumn("SimOperator", "devices");
        migrationBuilder.DropColumn("MaximumAllowedFlowRate", "devices");
        migrationBuilder.DropColumn("IsArchived", "devices");
    }
}
