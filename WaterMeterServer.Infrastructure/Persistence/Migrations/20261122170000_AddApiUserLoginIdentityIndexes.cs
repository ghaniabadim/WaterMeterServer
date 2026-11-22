using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261122170000_AddApiUserLoginIdentityIndexes")]
public sealed class AddApiUserLoginIdentityIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_api_users_NationalId",
            table: "api_users",
            column: "NationalId",
            filter: "\"NationalId\" IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_api_users_MobilePhone",
            table: "api_users",
            column: "MobilePhone",
            filter: "\"MobilePhone\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_api_users_NationalId", table: "api_users");
        migrationBuilder.DropIndex(name: "IX_api_users_MobilePhone", table: "api_users");
    }
}
