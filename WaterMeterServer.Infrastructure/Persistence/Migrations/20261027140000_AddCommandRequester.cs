using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261027140000_AddCommandRequester")]
public partial class AddCommandRequester : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "RequestedBy",
            table: "device_command_logs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_device_command_logs_DeviceId_CreatedAt",
            table: "device_command_logs",
            columns: new[] { "DeviceId", "CreatedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_device_command_logs_DeviceId_CreatedAt",
            table: "device_command_logs");

        migrationBuilder.DropColumn(
            name: "RequestedBy",
            table: "device_command_logs");
    }
}
