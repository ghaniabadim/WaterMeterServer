using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

public partial class AddStableReportIds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "ReportId", table: "telemetry_records", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ReportId", table: "daily_frozen_logs", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ReportId", table: "alarm_status_logs", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.CreateIndex(name: "IX_telemetry_records_ReportId", table: "telemetry_records", column: "ReportId", unique: true, filter: "\"ReportId\" IS NOT NULL");
        migrationBuilder.CreateIndex(name: "IX_daily_frozen_logs_ReportId", table: "daily_frozen_logs", column: "ReportId", unique: true, filter: "\"ReportId\" IS NOT NULL");
        migrationBuilder.CreateIndex(name: "IX_alarm_status_logs_ReportId", table: "alarm_status_logs", column: "ReportId", unique: true, filter: "\"ReportId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_telemetry_records_ReportId", table: "telemetry_records");
        migrationBuilder.DropIndex(name: "IX_daily_frozen_logs_ReportId", table: "daily_frozen_logs");
        migrationBuilder.DropIndex(name: "IX_alarm_status_logs_ReportId", table: "alarm_status_logs");
        migrationBuilder.DropColumn(name: "ReportId", table: "telemetry_records");
        migrationBuilder.DropColumn(name: "ReportId", table: "daily_frozen_logs");
        migrationBuilder.DropColumn(name: "ReportId", table: "alarm_status_logs");
    }
}
