using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Application.Services
{
    public sealed class WaterUsageAggregationService
    {
        public async Task AggregateAsync(
            WaterMeterDbContext db,
            IReadOnlyCollection<TelemetryRecord> records,
            CancellationToken cancellationToken = default)
        {
            var validRecords = records
                .Where(x => x.PositiveCumulative >= 0 && x.ReverseCumulative >= 0)
                .ToArray();
            if (validRecords.Length == 0) return;

            var deviceIds = validRecords.Select(x => x.DeviceId).Distinct().ToArray();
            var timeZoneIds = await db.Devices.AsNoTracking()
                .Where(device => deviceIds.Contains(device.Id))
                .Select(device => new { device.Id, TimeZoneId = device.Tenant == null ? null : device.Tenant.TimeZone })
                .ToDictionaryAsync(device => device.Id, device => ResolveTimeZone(device.TimeZoneId), cancellationToken);
            var hourlyGroups = validRecords
                .GroupBy(x => new HourlyKey(x.DeviceId, TruncateToHour(x.RecordedAt)))
                .ToArray();
            var hourStarts = hourlyGroups.Select(x => x.Key.HourStart).Distinct().ToArray();
            var hourlyRows = await db.HourlyWaterUsages
                .Where(x => deviceIds.Contains(x.DeviceId) && hourStarts.Contains(x.HourStart))
                .ToDictionaryAsync(x => new HourlyKey(x.DeviceId, x.HourStart), cancellationToken);
            foreach (var group in hourlyGroups)
            {
                if (!hourlyRows.TryGetValue(group.Key, out var row))
                {
                    row = new HourlyWaterUsage { DeviceId = group.Key.DeviceId, HourStart = group.Key.HourStart };
                    db.HourlyWaterUsages.Add(row);
                    hourlyRows.Add(group.Key, row);
                }
                Apply(row, group);
            }

            var dailyGroups = validRecords
                .GroupBy(x => new DailyKey(x.DeviceId, ToLocalDate(x.RecordedAt, timeZoneIds[x.DeviceId])))
                .ToArray();
            var usageDates = dailyGroups.Select(x => x.Key.UsageDate).Distinct().ToArray();
            var dailyRows = await db.DailyWaterUsages
                .Where(x => deviceIds.Contains(x.DeviceId) && usageDates.Contains(x.UsageDate))
                .ToDictionaryAsync(x => new DailyKey(x.DeviceId, x.UsageDate), cancellationToken);
            foreach (var group in dailyGroups)
            {
                if (!dailyRows.TryGetValue(group.Key, out var row))
                {
                    row = new DailyWaterUsage { DeviceId = group.Key.DeviceId, UsageDate = group.Key.UsageDate };
                    db.DailyWaterUsages.Add(row);
                    dailyRows.Add(group.Key, row);
                }
                Apply(row, group);
            }

            var monthlyGroups = validRecords
                .GroupBy(x =>
                {
                    var date = x.RecordedAt.InZone(timeZoneIds[x.DeviceId]);
                    return new MonthlyKey(x.DeviceId, date.Year, date.Month);
                })
                .ToArray();
            var years = monthlyGroups.Select(x => x.Key.UsageYear).Distinct().ToArray();
            var months = monthlyGroups.Select(x => x.Key.UsageMonth).Distinct().ToArray();
            var monthlyRows = await db.MonthlyWaterUsages
                .Where(x => deviceIds.Contains(x.DeviceId) && years.Contains(x.UsageYear) && months.Contains(x.UsageMonth))
                .ToDictionaryAsync(x => new MonthlyKey(x.DeviceId, x.UsageYear, x.UsageMonth), cancellationToken);
            foreach (var group in monthlyGroups)
            {
                if (!monthlyRows.TryGetValue(group.Key, out var row))
                {
                    row = new MonthlyWaterUsage
                    {
                        DeviceId = group.Key.DeviceId,
                        UsageYear = group.Key.UsageYear,
                        UsageMonth = group.Key.UsageMonth
                    };
                    db.MonthlyWaterUsages.Add(row);
                    monthlyRows.Add(group.Key, row);
                }
                Apply(row, group);
            }
        }

        private readonly record struct HourlyKey(long DeviceId, Instant HourStart);
        private readonly record struct DailyKey(long DeviceId, LocalDate UsageDate);
        private readonly record struct MonthlyKey(long DeviceId, int UsageYear, int UsageMonth);

        private static void Apply<T>(T row, IEnumerable<TelemetryRecord> source)
            where T : class
        {
            var records = source.OrderBy(x => x.RecordedAt).ToList();
            var first = records[0];
            var last = records[^1];

            switch (row)
            {
                case HourlyWaterUsage hourly:
                    ApplyValues(
                        records, hourly.FirstReadingAt, hourly.LastReadingAt,
                        hourly.InitialPositiveCumulative, hourly.FinalPositiveCumulative,
                        hourly.InitialReverseCumulative, hourly.FinalReverseCumulative,
                        (firstAt, lastAt, initialPositive, finalPositive, initialReverse, finalReverse, count) =>
                        {
                            hourly.FirstReadingAt = firstAt;
                            hourly.LastReadingAt = lastAt;
                            hourly.InitialPositiveCumulative = initialPositive;
                            hourly.FinalPositiveCumulative = finalPositive;
                            hourly.InitialReverseCumulative = initialReverse;
                            hourly.FinalReverseCumulative = finalReverse;
                            hourly.SampleCount += count;
                            hourly.PositiveUsage = Math.Max(0, finalPositive - initialPositive);
                            hourly.ReverseUsage = Math.Max(0, finalReverse - initialReverse);
                            hourly.NetUsage = Math.Max(0, hourly.PositiveUsage - hourly.ReverseUsage);
                            hourly.UpdatedAt = DateTime.UtcNow;
                        });
                    break;
                case DailyWaterUsage daily:
                    ApplyValues(
                        records, daily.FirstReadingAt, daily.LastReadingAt,
                        daily.InitialPositiveCumulative, daily.FinalPositiveCumulative,
                        daily.InitialReverseCumulative, daily.FinalReverseCumulative,
                        (firstAt, lastAt, initialPositive, finalPositive, initialReverse, finalReverse, count) =>
                        {
                            daily.FirstReadingAt = firstAt;
                            daily.LastReadingAt = lastAt;
                            daily.InitialPositiveCumulative = initialPositive;
                            daily.FinalPositiveCumulative = finalPositive;
                            daily.InitialReverseCumulative = initialReverse;
                            daily.FinalReverseCumulative = finalReverse;
                            daily.SampleCount += count;
                            daily.PositiveUsage = Math.Max(0, finalPositive - initialPositive);
                            daily.ReverseUsage = Math.Max(0, finalReverse - initialReverse);
                            daily.NetUsage = Math.Max(0, daily.PositiveUsage - daily.ReverseUsage);
                            daily.UpdatedAt = DateTime.UtcNow;
                        });
                    break;
                case MonthlyWaterUsage monthly:
                    ApplyValues(
                        records, monthly.FirstReadingAt, monthly.LastReadingAt,
                        monthly.InitialPositiveCumulative, monthly.FinalPositiveCumulative,
                        monthly.InitialReverseCumulative, monthly.FinalReverseCumulative,
                        (firstAt, lastAt, initialPositive, finalPositive, initialReverse, finalReverse, count) =>
                        {
                            monthly.FirstReadingAt = firstAt;
                            monthly.LastReadingAt = lastAt;
                            monthly.InitialPositiveCumulative = initialPositive;
                            monthly.FinalPositiveCumulative = finalPositive;
                            monthly.InitialReverseCumulative = initialReverse;
                            monthly.FinalReverseCumulative = finalReverse;
                            monthly.SampleCount += count;
                            monthly.PositiveUsage = Math.Max(0, finalPositive - initialPositive);
                            monthly.ReverseUsage = Math.Max(0, finalReverse - initialReverse);
                            monthly.NetUsage = Math.Max(0, monthly.PositiveUsage - monthly.ReverseUsage);
                            monthly.UpdatedAt = DateTime.UtcNow;
                        });
                    break;
            }
        }

        private static void ApplyValues(
            IReadOnlyList<TelemetryRecord> records,
            Instant existingFirstAt,
            Instant existingLastAt,
            double existingInitialPositive,
            double existingFinalPositive,
            double existingInitialReverse,
            double existingFinalReverse,
            Action<Instant, Instant, double, double, double, double, int> apply)
        {
            var first = records[0];
            var last = records[^1];
            var hasExisting = existingLastAt != default;
            var firstAt = hasExisting && existingFirstAt < first.RecordedAt ? existingFirstAt : first.RecordedAt;
            var lastAt = hasExisting && existingLastAt > last.RecordedAt ? existingLastAt : last.RecordedAt;
            var initialPositive = hasExisting
                ? Math.Min(existingInitialPositive, first.PositiveCumulative)
                : first.PositiveCumulative;
            var finalPositive = hasExisting
                ? Math.Max(existingFinalPositive, last.PositiveCumulative)
                : last.PositiveCumulative;
            var initialReverse = hasExisting
                ? Math.Min(existingInitialReverse, first.ReverseCumulative)
                : first.ReverseCumulative;
            var finalReverse = hasExisting
                ? Math.Max(existingFinalReverse, last.ReverseCumulative)
                : last.ReverseCumulative;
            apply(firstAt, lastAt, initialPositive, finalPositive, initialReverse, finalReverse, records.Count);
        }

        private static Instant TruncateToHour(Instant value)
        {
            var utc = value.ToDateTimeUtc();
            return Instant.FromDateTimeUtc(new DateTime(
                utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc));
        }

        private static LocalDate ToLocalDate(Instant value, DateTimeZone timeZone) => value.InZone(timeZone).Date;

        private static DateTimeZone ResolveTimeZone(string? timeZoneId)
        {
            if (string.IsNullOrWhiteSpace(timeZoneId)) return DateTimeZone.Utc;
            return DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZoneId)
                ?? throw new InvalidOperationException($"Tenant timezone '{timeZoneId}' is not a valid IANA time zone.");
        }
    }
}
