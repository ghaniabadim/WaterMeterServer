using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261027160000_AddDeviceModels")]
public sealed class AddDeviceModels : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "device_models",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                TechnologyCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                ProtocolProfileCode = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                IsProtocolSupported = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_device_models", x => x.Id));

        migrationBuilder.CreateTable(
            name: "device_model_capabilities",
            columns: table => new
            {
                DeviceModelId = table.Column<long>(type: "bigint", nullable: false),
                Code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_device_model_capabilities", x => new { x.DeviceModelId, x.Code });
                table.ForeignKey("FK_device_model_capabilities_device_models_DeviceModelId",
                    x => x.DeviceModelId, "device_models", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.Sql(
            "INSERT INTO device_models (\"Id\", \"Code\", \"Name\", \"TechnologyCode\", \"ProtocolProfileCode\", \"IsActive\", \"IsProtocolSupported\") " +
            "VALUES (1, 'electromagnetic-generic-v03', 'Generic electromagnetic meter (V0.3)', " +
            "'electromagnetic', 'iranian-electromagnetic-v0.3', TRUE, TRUE)");
        migrationBuilder.Sql(
            "SELECT setval(pg_get_serial_sequence('device_models', 'Id'), " +
            "(SELECT MAX(\"Id\") FROM device_models), TRUE)");

        migrationBuilder.AddColumn<long>(
            name: "DeviceModelId",
            table: "devices",
            type: "bigint",
            nullable: true);

        migrationBuilder.Sql("UPDATE devices SET \"DeviceModelId\" = 1 WHERE \"DeviceModelId\" IS NULL");

        migrationBuilder.AlterColumn<long>(
            name: "DeviceModelId",
            table: "devices",
            type: "bigint",
            nullable: false,
            defaultValue: 1L,
            oldClrType: typeof(long),
            oldType: "bigint",
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_device_models_Code",
            table: "device_models",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_device_models_TechnologyCode_ProtocolProfileCode_IsActive",
            table: "device_models",
            columns: new[] { "TechnologyCode", "ProtocolProfileCode", "IsActive" });

        migrationBuilder.CreateIndex(
            name: "IX_devices_DeviceModelId",
            table: "devices",
            column: "DeviceModelId");

        migrationBuilder.AddForeignKey(
            name: "FK_devices_device_models_DeviceModelId",
            table: "devices",
            column: "DeviceModelId",
            principalTable: "device_models",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_devices_device_models_DeviceModelId", "devices");
        migrationBuilder.DropTable("device_model_capabilities");
        migrationBuilder.DropIndex("IX_devices_DeviceModelId", "devices");
        migrationBuilder.DropColumn("DeviceModelId", "devices");
        migrationBuilder.DropTable("device_models");
    }
}
