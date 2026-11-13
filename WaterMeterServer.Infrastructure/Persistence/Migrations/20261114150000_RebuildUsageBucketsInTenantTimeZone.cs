using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261114150000_RebuildUsageBucketsInTenantTimeZone")]
public sealed class RebuildUsageBucketsInTenantTimeZone : Migration
{
    private const string TenantZone = "COALESCE(tenant.\"TimeZone\", 'UTC')";

    protected override void Up(MigrationBuilder migrationBuilder) => Rebuild(migrationBuilder, TenantZone);

    protected override void Down(MigrationBuilder migrationBuilder) => Rebuild(migrationBuilder, "'UTC'");

    private static void Rebuild(MigrationBuilder migrationBuilder, string timeZoneExpression)
    {
        migrationBuilder.Sql("DELETE FROM daily_water_usages; DELETE FROM monthly_water_usages;");
        migrationBuilder.Sql($"""
            INSERT INTO daily_water_usages (
                "DeviceId", "UsageDate", "FirstReadingAt", "LastReadingAt",
                "InitialPositiveCumulative", "FinalPositiveCumulative",
                "InitialReverseCumulative", "FinalReverseCumulative",
                "PositiveUsage", "ReverseUsage", "NetUsage", "SampleCount", "UpdatedAt")
            SELECT grouped."DeviceId", grouped.usage_date,
                MIN(grouped."FirstReadingAt"), MAX(grouped."LastReadingAt"),
                (array_agg(grouped."InitialPositiveCumulative" ORDER BY grouped."FirstReadingAt"))[1],
                (array_agg(grouped."FinalPositiveCumulative" ORDER BY grouped."LastReadingAt" DESC))[1],
                (array_agg(grouped."InitialReverseCumulative" ORDER BY grouped."FirstReadingAt"))[1],
                (array_agg(grouped."FinalReverseCumulative" ORDER BY grouped."LastReadingAt" DESC))[1],
                SUM(grouped."PositiveUsage"), SUM(grouped."ReverseUsage"), SUM(grouped."NetUsage"),
                SUM(grouped."SampleCount"), CURRENT_TIMESTAMP
            FROM (
                SELECT hourly.*, (hourly."HourStart" AT TIME ZONE {timeZoneExpression})::date AS usage_date
                FROM hourly_water_usages AS hourly
                JOIN devices AS device ON device."Id" = hourly."DeviceId"
                LEFT JOIN "Tenants" AS tenant ON tenant."Id" = device."TenantId"
            ) AS grouped
            GROUP BY grouped."DeviceId", grouped.usage_date;

            INSERT INTO monthly_water_usages (
                "DeviceId", "UsageYear", "UsageMonth", "FirstReadingAt", "LastReadingAt",
                "InitialPositiveCumulative", "FinalPositiveCumulative",
                "InitialReverseCumulative", "FinalReverseCumulative",
                "PositiveUsage", "ReverseUsage", "NetUsage", "SampleCount", "UpdatedAt")
            SELECT grouped."DeviceId", grouped.usage_year, grouped.usage_month,
                MIN(grouped."FirstReadingAt"), MAX(grouped."LastReadingAt"),
                (array_agg(grouped."InitialPositiveCumulative" ORDER BY grouped."FirstReadingAt"))[1],
                (array_agg(grouped."FinalPositiveCumulative" ORDER BY grouped."LastReadingAt" DESC))[1],
                (array_agg(grouped."InitialReverseCumulative" ORDER BY grouped."FirstReadingAt"))[1],
                (array_agg(grouped."FinalReverseCumulative" ORDER BY grouped."LastReadingAt" DESC))[1],
                SUM(grouped."PositiveUsage"), SUM(grouped."ReverseUsage"), SUM(grouped."NetUsage"),
                SUM(grouped."SampleCount"), CURRENT_TIMESTAMP
            FROM (
                SELECT hourly.*,
                    EXTRACT(YEAR FROM hourly."HourStart" AT TIME ZONE {timeZoneExpression})::integer AS usage_year,
                    EXTRACT(MONTH FROM hourly."HourStart" AT TIME ZONE {timeZoneExpression})::integer AS usage_month
                FROM hourly_water_usages AS hourly
                JOIN devices AS device ON device."Id" = hourly."DeviceId"
                LEFT JOIN "Tenants" AS tenant ON tenant."Id" = device."TenantId"
            ) AS grouped
            GROUP BY grouped."DeviceId", grouped.usage_year, grouped.usage_month;
            """);
    }
}
