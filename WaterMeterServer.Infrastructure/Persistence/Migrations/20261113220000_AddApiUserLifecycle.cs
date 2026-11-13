using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261113220000_AddApiUserLifecycle")]
public sealed class AddApiUserLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("IsPendingReview", "api_users", "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<bool>("IsArchived", "api_users", "boolean", nullable: false, defaultValue: false);
        migrationBuilder.CreateIndex("IX_api_users_IsArchived_IsPendingReview_IsActive", "api_users",
            new[] { "IsArchived", "IsPendingReview", "IsActive" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_api_users_IsArchived_IsPendingReview_IsActive", "api_users");
        migrationBuilder.DropColumn("IsPendingReview", "api_users");
        migrationBuilder.DropColumn("IsArchived", "api_users");
    }
}
