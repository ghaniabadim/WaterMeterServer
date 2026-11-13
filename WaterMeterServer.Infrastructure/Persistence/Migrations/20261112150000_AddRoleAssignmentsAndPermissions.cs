using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[Migration("20261112150000_AddRoleAssignmentsAndPermissions")]
[DbContext(typeof(WaterMeterDbContext))]
public partial class AddRoleAssignmentsAndPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Permissions",
            table: "role_definitions",
            type: "jsonb",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<long>(
            name: "RoleDefinitionId",
            table: "api_users",
            type: "bigint",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_api_users_RoleDefinitionId",
            table: "api_users",
            column: "RoleDefinitionId");

        migrationBuilder.AddForeignKey(
            name: "FK_api_users_role_definitions_RoleDefinitionId",
            table: "api_users",
            column: "RoleDefinitionId",
            principalTable: "role_definitions",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.Sql("""
            UPDATE role_definitions SET "Permissions" =
                CASE "Code"
                    WHEN 'admin' THEN '["users.manage","roles.manage","data.read","data.write"]'::jsonb
                    WHEN 'customer' THEN '["data.read"]'::jsonb
                    ELSE '["data.read","data.write"]'::jsonb
                END;
            UPDATE api_users u SET "RoleDefinitionId" = r."Id"
            FROM role_definitions r
            WHERE r."Code" = CASE u."Role" WHEN 0 THEN 'customer' WHEN 1 THEN 'technician' WHEN 2 THEN 'admin' END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_api_users_role_definitions_RoleDefinitionId", "api_users");
        migrationBuilder.DropIndex("IX_api_users_RoleDefinitionId", "api_users");
        migrationBuilder.DropColumn("RoleDefinitionId", "api_users");
        migrationBuilder.DropColumn("Permissions", "role_definitions");
    }
}
