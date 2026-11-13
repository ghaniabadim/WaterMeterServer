using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261114130000_AddTenantHierarchyAndUserMemberships")]
public sealed class AddTenantHierarchyAndUserMemberships : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("ParentId", "Tenants", "bigint", nullable: true);
        migrationBuilder.CreateIndex("IX_Tenants_ParentId", "Tenants", "ParentId");
        migrationBuilder.AddForeignKey(
            name: "FK_Tenants_Tenants_ParentId",
            table: "Tenants",
            column: "ParentId",
            principalTable: "Tenants",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
        migrationBuilder.CreateTable(
            name: "api_user_tenants",
            columns: table => new
            {
                ApiUserId = table.Column<long>(type: "bigint", nullable: false),
                TenantId = table.Column<long>(type: "bigint", nullable: false),
                AssignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_api_user_tenants", x => new { x.ApiUserId, x.TenantId });
                table.ForeignKey("FK_api_user_tenants_Tenants_TenantId", x => x.TenantId,
                    "Tenants", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_api_user_tenants_api_users_ApiUserId", x => x.ApiUserId,
                    "api_users", "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_api_user_tenants_TenantId", "api_user_tenants", "TenantId");
        migrationBuilder.Sql("""
            INSERT INTO api_user_tenants ("ApiUserId", "TenantId", "AssignedAt")
            SELECT "Id", "TenantId", CURRENT_TIMESTAMP FROM api_users WHERE "TenantId" IS NOT NULL
            ON CONFLICT DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("api_user_tenants");
        migrationBuilder.DropForeignKey("FK_Tenants_Tenants_ParentId", "Tenants");
        migrationBuilder.DropIndex("IX_Tenants_ParentId", "Tenants");
        migrationBuilder.DropColumn("ParentId", "Tenants");
    }
}
