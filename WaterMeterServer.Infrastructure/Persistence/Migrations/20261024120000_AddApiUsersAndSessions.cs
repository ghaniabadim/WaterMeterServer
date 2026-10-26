using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

public partial class AddApiUsersAndSessions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "api_users",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                NormalizedUsername = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                PasswordHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                Role = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<long>(type: "bigint", nullable: true),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                LastLoginAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_api_users", x => x.Id);
                table.ForeignKey(
                    name: "FK_api_users_Tenants_TenantId",
                    column: x => x.TenantId,
                    principalTable: "Tenants",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "api_user_sessions",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                UserId = table.Column<long>(type: "bigint", nullable: false),
                TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_api_user_sessions", x => x.Id);
                table.ForeignKey(
                    name: "FK_api_user_sessions_api_users_UserId",
                    column: x => x.UserId,
                    principalTable: "api_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_api_users_NormalizedUsername",
            table: "api_users",
            column: "NormalizedUsername",
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_api_users_TenantId",
            table: "api_users",
            column: "TenantId");
        migrationBuilder.CreateIndex(
            name: "IX_api_user_sessions_TokenHash",
            table: "api_user_sessions",
            column: "TokenHash",
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_api_user_sessions_UserId_RevokedAt_ExpiresAt",
            table: "api_user_sessions",
            columns: new[] { "UserId", "RevokedAt", "ExpiresAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "api_user_sessions");
        migrationBuilder.DropTable(name: "api_users");
    }
}
