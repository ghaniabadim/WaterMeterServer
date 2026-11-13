using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261114170000_AddUniqueTenantCode")]
public sealed class AddUniqueTenantCode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM "Tenants" GROUP BY "Code" HAVING COUNT(*) > 1
                ) THEN
                    RAISE EXCEPTION 'Cannot add unique Tenant code index: duplicate codes exist. Resolve duplicate Tenant codes before applying this migration.';
                END IF;
            END;
            $$;
            """);
        migrationBuilder.CreateIndex(
            name: "IX_Tenants_Code",
            table: "Tenants",
            column: "Code",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropIndex(name: "IX_Tenants_Code", table: "Tenants");
}
