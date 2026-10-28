using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261028210000_AddDeviceSettingSnapshots")]
public sealed class AddDeviceSettingSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "device_setting_snapshots",
            columns: table => new
            {
                DeviceId = table.Column<long>(type: "bigint", nullable: false),
                CommandId = table.Column<int>(type: "integer", nullable: false),
                RawValue = table.Column<byte[]>(type: "bytea", nullable: false),
                ValueType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                ValueJson = table.Column<string>(type: "jsonb", nullable: false),
                ObservedAt = table.Column<NodaTime.Instant>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_device_setting_snapshots", x => new { x.DeviceId, x.CommandId });
                table.ForeignKey(
                    name: "FK_device_setting_snapshots_devices_DeviceId",
                    column: x => x.DeviceId,
                    principalTable: "devices",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_device_setting_snapshots_ObservedAt",
            table: "device_setting_snapshots",
            column: "ObservedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "device_setting_snapshots");
}
