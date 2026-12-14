using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261210090000_BackfillUsageFromPeriodicTelemetry")]
public sealed class BackfillUsageFromPeriodicTelemetry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM hourly_water_usages; DELETE FROM daily_water_usages; DELETE FROM monthly_water_usages;");
        migrationBuilder.Sql("""
            CREATE TEMP TABLE usage_report_deltas ON COMMIT DROP AS
            SELECT report."DeviceId", report."RecordedAt",
                report."PositiveCumulative", report."ReverseCumulative",
                COALESCE(LAG(report."PositiveCumulative") OVER report_order,
                    report."PositiveCumulative") AS "PreviousPositiveCumulative",
                COALESCE(LAG(report."ReverseCumulative") OVER report_order,
                    report."ReverseCumulative") AS "PreviousReverseCumulative",
                GREATEST(report."PositiveCumulative" - COALESCE(
                    LAG(report."PositiveCumulative") OVER report_order,
                    report."PositiveCumulative"), 0) AS "PositiveDelta",
                GREATEST(report."ReverseCumulative" - COALESCE(
                    LAG(report."ReverseCumulative") OVER report_order,
                    report."ReverseCumulative"), 0) AS "ReverseDelta"
            FROM telemetry_records AS report
            WHERE report."PositiveCumulative" >= 0 AND report."ReverseCumulative" >= 0
            WINDOW report_order AS (
                PARTITION BY report."DeviceId" ORDER BY report."RecordedAt"
            );
            """);

        migrationBuilder.Sql("""
            INSERT INTO hourly_water_usages (
                "DeviceId", "HourStart", "FirstReadingAt", "LastReadingAt",
                "InitialPositiveCumulative", "FinalPositiveCumulative",
                "InitialReverseCumulative", "FinalReverseCumulative",
                "PositiveUsage", "ReverseUsage", "NetUsage", "SampleCount", "UpdatedAt")
            SELECT usage."DeviceId",
                date_trunc('hour', usage."RecordedAt" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC',
                MIN(usage."RecordedAt"), MAX(usage."RecordedAt"),
                (array_agg(usage."PreviousPositiveCumulative" ORDER BY usage."RecordedAt"))[1],
                (array_agg(usage."PositiveCumulative" ORDER BY usage."RecordedAt" DESC))[1],
                (array_agg(usage."PreviousReverseCumulative" ORDER BY usage."RecordedAt"))[1],
                (array_agg(usage."ReverseCumulative" ORDER BY usage."RecordedAt" DESC))[1],
                SUM(usage."PositiveDelta"), SUM(usage."ReverseDelta"),
                GREATEST(SUM(usage."PositiveDelta") - SUM(usage."ReverseDelta"), 0),
                COUNT(*)::integer, CURRENT_TIMESTAMP
            FROM usage_report_deltas AS usage
            GROUP BY usage."DeviceId",
                date_trunc('hour', usage."RecordedAt" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC';
            """);

        migrationBuilder.Sql("""
            INSERT INTO daily_water_usages (
                "DeviceId", "UsageDate", "FirstReadingAt", "LastReadingAt",
                "InitialPositiveCumulative", "FinalPositiveCumulative",
                "InitialReverseCumulative", "FinalReverseCumulative",
                "PositiveUsage", "ReverseUsage", "NetUsage", "SampleCount", "UpdatedAt")
            SELECT usage."DeviceId", usage.usage_date,
                MIN(usage."RecordedAt"), MAX(usage."RecordedAt"),
                (array_agg(usage."PreviousPositiveCumulative" ORDER BY usage."RecordedAt"))[1],
                (array_agg(usage."PositiveCumulative" ORDER BY usage."RecordedAt" DESC))[1],
                (array_agg(usage."PreviousReverseCumulative" ORDER BY usage."RecordedAt"))[1],
                (array_agg(usage."ReverseCumulative" ORDER BY usage."RecordedAt" DESC))[1],
                SUM(usage."PositiveDelta"), SUM(usage."ReverseDelta"),
                GREATEST(SUM(usage."PositiveDelta") - SUM(usage."ReverseDelta"), 0),
                COUNT(*)::integer, CURRENT_TIMESTAMP
            FROM (
                SELECT delta.*, (delta."RecordedAt" AT TIME ZONE
                    COALESCE(tenant."TimeZone", 'UTC'))::date AS usage_date
                FROM usage_report_deltas AS delta
                JOIN devices AS device ON device."Id" = delta."DeviceId"
                LEFT JOIN "Tenants" AS tenant ON tenant."Id" = device."TenantId"
            ) AS usage
            GROUP BY usage."DeviceId", usage.usage_date;
            """);

        migrationBuilder.Sql("""
            INSERT INTO monthly_water_usages (
                "DeviceId", "UsageYear", "UsageMonth", "FirstReadingAt", "LastReadingAt",
                "InitialPositiveCumulative", "FinalPositiveCumulative",
                "InitialReverseCumulative", "FinalReverseCumulative",
                "PositiveUsage", "ReverseUsage", "NetUsage", "SampleCount", "UpdatedAt")
            SELECT usage."DeviceId", usage.usage_year, usage.usage_month,
                MIN(usage."RecordedAt"), MAX(usage."RecordedAt"),
                (array_agg(usage."PreviousPositiveCumulative" ORDER BY usage."RecordedAt"))[1],
                (array_agg(usage."PositiveCumulative" ORDER BY usage."RecordedAt" DESC))[1],
                (array_agg(usage."PreviousReverseCumulative" ORDER BY usage."RecordedAt"))[1],
                (array_agg(usage."ReverseCumulative" ORDER BY usage."RecordedAt" DESC))[1],
                SUM(usage."PositiveDelta"), SUM(usage."ReverseDelta"),
                GREATEST(SUM(usage."PositiveDelta") - SUM(usage."ReverseDelta"), 0),
                COUNT(*)::integer, CURRENT_TIMESTAMP
            FROM (
                SELECT delta.*,
                    EXTRACT(YEAR FROM delta."RecordedAt" AT TIME ZONE
                        COALESCE(tenant."TimeZone", 'UTC'))::integer AS usage_year,
                    EXTRACT(MONTH FROM delta."RecordedAt" AT TIME ZONE
                        COALESCE(tenant."TimeZone", 'UTC'))::integer AS usage_month
                FROM usage_report_deltas AS delta
                JOIN devices AS device ON device."Id" = delta."DeviceId"
                LEFT JOIN "Tenants" AS tenant ON tenant."Id" = device."TenantId"
            ) AS usage
            GROUP BY usage."DeviceId", usage.usage_year, usage.usage_month;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Usage buckets are derived data. Keep the rebuilt rows on rollback rather than deleting them.
    }
}
