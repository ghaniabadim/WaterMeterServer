using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261026160000_AddSubscribersAndOperatingUnits")]
public partial class AddSubscribersAndOperatingUnits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "operating_units",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TenantId = table.Column<long>(type: "bigint", nullable: false),
                Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                ParentId = table.Column<long>(type: "bigint", nullable: true),
                OfficeAddress = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                Phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                ContactUserId = table.Column<long>(type: "bigint", nullable: true),
                BoundaryGeoJson = table.Column<string>(type: "jsonb", nullable: true),
                IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_operating_units", x => x.Id);
                table.ForeignKey("FK_operating_units_Tenants_TenantId", x => x.TenantId,
                    "Tenants", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_operating_units_operating_units_ParentId", x => x.ParentId,
                    "operating_units", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_operating_units_api_users_ContactUserId", x => x.ContactUserId,
                    "api_users", "Id", onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "subscribers",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TenantId = table.Column<long>(type: "bigint", nullable: false),
                OperatingUnitId = table.Column<long>(type: "bigint", nullable: true),
                Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                NationalId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                Phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                MessagingEnabled = table.Column<bool>(type: "boolean", nullable: false),
                Province = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Address = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_subscribers", x => x.Id);
                table.ForeignKey("FK_subscribers_Tenants_TenantId", x => x.TenantId,
                    "Tenants", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_subscribers_operating_units_OperatingUnitId", x => x.OperatingUnitId,
                    "operating_units", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "api_user_operating_units",
            columns: table => new
            {
                ApiUserId = table.Column<long>(type: "bigint", nullable: false),
                OperatingUnitId = table.Column<long>(type: "bigint", nullable: false),
                AssignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_api_user_operating_units", x => new { x.ApiUserId, x.OperatingUnitId });
                table.ForeignKey("FK_api_user_operating_units_api_users_ApiUserId", x => x.ApiUserId,
                    "api_users", "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_api_user_operating_units_operating_units_OperatingUnitId", x => x.OperatingUnitId,
                    "operating_units", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "subscriptions",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TenantId = table.Column<long>(type: "bigint", nullable: false),
                SubscriberId = table.Column<long>(type: "bigint", nullable: false),
                OperatingUnitId = table.Column<long>(type: "bigint", nullable: true),
                AccountNumber = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_subscriptions", x => x.Id);
                table.ForeignKey("FK_subscriptions_Tenants_TenantId", x => x.TenantId,
                    "Tenants", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_subscriptions_subscribers_SubscriberId", x => x.SubscriberId,
                    "subscribers", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_subscriptions_operating_units_OperatingUnitId", x => x.OperatingUnitId,
                    "operating_units", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.AddColumn<long>("SubscriptionId", "devices", type: "bigint", nullable: true);
        migrationBuilder.AddColumn<long>("OperatingUnitId", "devices", type: "bigint", nullable: true);
        migrationBuilder.AddColumn<double>("InstallationLatitude", "devices", type: "double precision", nullable: true);
        migrationBuilder.AddColumn<double>("InstallationLongitude", "devices", type: "double precision", nullable: true);
        migrationBuilder.AddColumn<string>("InstallationAddress", "devices", type: "text", nullable: true);
        migrationBuilder.CreateIndex("IX_devices_SubscriptionId", "devices", "SubscriptionId");
        migrationBuilder.CreateIndex("IX_devices_TenantId_OperatingUnitId", "devices", new[] { "TenantId", "OperatingUnitId" });
        migrationBuilder.CreateIndex("IX_devices_OperatingUnitId", "devices", "OperatingUnitId");
        migrationBuilder.DropIndex("IX_devices_TenantId", "devices");
        migrationBuilder.AddForeignKey("FK_devices_operating_units_OperatingUnitId", "devices",
            "OperatingUnitId", "operating_units", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_devices_subscriptions_SubscriptionId", "devices",
            "SubscriptionId", "subscriptions", principalColumn: "Id", onDelete: ReferentialAction.Restrict);

        migrationBuilder.CreateIndex("IX_api_user_operating_units_OperatingUnitId", "api_user_operating_units", "OperatingUnitId");
        migrationBuilder.CreateIndex("IX_operating_units_ContactUserId", "operating_units", "ContactUserId");
        migrationBuilder.CreateIndex("IX_operating_units_ParentId", "operating_units", "ParentId");
        migrationBuilder.CreateIndex("IX_operating_units_TenantId_ParentId_IsArchived", "operating_units", new[] { "TenantId", "ParentId", "IsArchived" });
        migrationBuilder.CreateIndex("IX_subscribers_OperatingUnitId", "subscribers", "OperatingUnitId");
        migrationBuilder.CreateIndex("IX_subscribers_TenantId_NationalId", "subscribers", new[] { "TenantId", "NationalId" }, unique: true, filter: "\"NationalId\" IS NOT NULL");
        migrationBuilder.CreateIndex("IX_subscribers_TenantId_OperatingUnitId_IsArchived", "subscribers", new[] { "TenantId", "OperatingUnitId", "IsArchived" });
        migrationBuilder.CreateIndex("IX_subscriptions_OperatingUnitId", "subscriptions", "OperatingUnitId");
        migrationBuilder.CreateIndex("IX_subscriptions_SubscriberId_IsArchived", "subscriptions", new[] { "SubscriberId", "IsArchived" });
        migrationBuilder.CreateIndex("IX_subscriptions_TenantId_AccountNumber", "subscriptions", new[] { "TenantId", "AccountNumber" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex("IX_devices_TenantId", "devices", "TenantId");
        migrationBuilder.DropForeignKey("FK_devices_operating_units_OperatingUnitId", "devices");
        migrationBuilder.DropForeignKey("FK_devices_subscriptions_SubscriptionId", "devices");
        migrationBuilder.DropIndex("IX_devices_SubscriptionId", "devices");
        migrationBuilder.DropIndex("IX_devices_TenantId_OperatingUnitId", "devices");
        migrationBuilder.DropIndex("IX_devices_OperatingUnitId", "devices");
        migrationBuilder.DropColumn("SubscriptionId", "devices");
        migrationBuilder.DropColumn("OperatingUnitId", "devices");
        migrationBuilder.DropColumn("InstallationLatitude", "devices");
        migrationBuilder.DropColumn("InstallationLongitude", "devices");
        migrationBuilder.DropColumn("InstallationAddress", "devices");
        migrationBuilder.DropTable("api_user_operating_units");
        migrationBuilder.DropTable("subscriptions");
        migrationBuilder.DropTable("subscribers");
        migrationBuilder.DropTable("operating_units");
    }
}
