using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261113210000_AddApiUserProfileFields")]
public sealed class AddApiUserProfileFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("FullName", "api_users", "character varying(200)", maxLength: 200, nullable: true);
        migrationBuilder.AddColumn<string>("NationalId", "api_users", "character varying(32)", maxLength: 32, nullable: true);
        migrationBuilder.AddColumn<string>("MobilePhone", "api_users", "character varying(32)", maxLength: 32, nullable: true);
        migrationBuilder.AddColumn<string>("Province", "api_users", "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>("City", "api_users", "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>("Address", "api_users", "character varying(1024)", maxLength: 1024, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("FullName", "api_users");
        migrationBuilder.DropColumn("NationalId", "api_users");
        migrationBuilder.DropColumn("MobilePhone", "api_users");
        migrationBuilder.DropColumn("Province", "api_users");
        migrationBuilder.DropColumn("City", "api_users");
        migrationBuilder.DropColumn("Address", "api_users");
    }
}
