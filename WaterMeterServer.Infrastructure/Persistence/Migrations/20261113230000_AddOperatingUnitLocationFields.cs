using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261113230000_AddOperatingUnitLocationFields")]
public sealed class AddOperatingUnitLocationFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Province", "operating_units", "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>("City", "operating_units", "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.CreateIndex("IX_operating_units_TenantId_Province_City_IsArchived", "operating_units",
            new[] { "TenantId", "Province", "City", "IsArchived" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_operating_units_TenantId_Province_City_IsArchived", "operating_units");
        migrationBuilder.DropColumn("Province", "operating_units");
        migrationBuilder.DropColumn("City", "operating_units");
    }
}
