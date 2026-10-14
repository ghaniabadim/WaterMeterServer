using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

public partial class AddCommandIdempotency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "IdempotencyKey",
            table: "device_command_logs",
            type: "character varying(67)",
            maxLength: 67,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_device_command_logs_DeviceId_IdempotencyKey",
            table: "device_command_logs",
            columns: new[] { "DeviceId", "IdempotencyKey" },
            unique: true,
            filter: "\"IdempotencyKey\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_device_command_logs_DeviceId_IdempotencyKey",
            table: "device_command_logs");
        migrationBuilder.DropColumn(name: "IdempotencyKey", table: "device_command_logs");
    }
}
