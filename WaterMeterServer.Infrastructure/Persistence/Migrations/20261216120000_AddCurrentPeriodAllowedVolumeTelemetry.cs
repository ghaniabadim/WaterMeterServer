using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261216120000_AddCurrentPeriodAllowedVolumeTelemetry")]
public sealed class AddCurrentPeriodAllowedVolumeTelemetry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "CurrentPeriodAllowedVolumeLiters",
            table: "telemetry_records",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "LastCurrentPeriodAllowedVolumeLiters",
            table: "devices",
            type: "double precision",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "CurrentPeriodAllowedVolumeLiters", table: "telemetry_records");
        migrationBuilder.DropColumn(name: "LastCurrentPeriodAllowedVolumeLiters", table: "devices");
    }
}
