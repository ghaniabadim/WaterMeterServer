using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

public partial class AddRetentionIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_daily_frozen_logs_ReceivedAt",
            table: "daily_frozen_logs",
            column: "ReceivedAt");

        migrationBuilder.CreateIndex(
            name: "IX_water_usage_records_ReceivedAt",
            table: "water_usage_records",
            column: "ReceivedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_daily_frozen_logs_ReceivedAt", table: "daily_frozen_logs");
        migrationBuilder.DropIndex(name: "IX_water_usage_records_ReceivedAt", table: "water_usage_records");
    }
}
