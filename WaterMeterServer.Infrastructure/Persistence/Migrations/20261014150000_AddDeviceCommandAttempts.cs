using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

public partial class AddDeviceCommandAttempts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "device_command_attempts",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                DeviceCommandLogId = table.Column<long>(type: "bigint", nullable: false),
                AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                SessionId = table.Column<long>(type: "bigint", nullable: false),
                SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                PreparedAt = table.Column<NodaTime.Instant>(type: "timestamp with time zone", nullable: false),
                SentAt = table.Column<NodaTime.Instant>(type: "timestamp with time zone", nullable: true),
                Outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Error = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_device_command_attempts", x => x.Id);
                table.ForeignKey("FK_device_command_attempts_device_command_logs_DeviceCommandLogId",
                    x => x.DeviceCommandLogId, "device_command_logs", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_device_command_attempts_DeviceCommandLogId_AttemptNumber",
            table: "device_command_attempts", columns: new[] { "DeviceCommandLogId", "AttemptNumber" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_device_command_attempts_Outcome_PreparedAt",
            table: "device_command_attempts", columns: new[] { "Outcome", "PreparedAt" });
        migrationBuilder.CreateIndex(name: "IX_device_command_attempts_SessionId_SequenceNumber",
            table: "device_command_attempts", columns: new[] { "SessionId", "SequenceNumber" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "device_command_attempts");
}
