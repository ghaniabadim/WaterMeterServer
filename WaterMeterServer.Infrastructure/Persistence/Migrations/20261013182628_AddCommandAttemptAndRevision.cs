using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCommandAttemptAndRevision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_device_command_logs_DeviceId",
                table: "device_command_logs");

            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "device_command_logs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "device_command_logs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_device_command_logs_DeviceId_Status_SentAt",
                table: "device_command_logs",
                columns: new[] { "DeviceId", "Status", "SentAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_device_command_logs_DeviceId_Status_SentAt",
                table: "device_command_logs");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "device_command_logs");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "device_command_logs");

            migrationBuilder.CreateIndex(
                name: "IX_device_command_logs_DeviceId",
                table: "device_command_logs",
                column: "DeviceId");
        }
    }
}
