using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261123180000_AddCountyToLocationRecords")]
public sealed class AddCountyToLocationRecords : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("County", "api_users", "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>("County", "subscribers", "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>("County", "operating_units", "character varying(100)", maxLength: 100, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("County", "api_users");
        migrationBuilder.DropColumn("County", "subscribers");
        migrationBuilder.DropColumn("County", "operating_units");
    }
}
