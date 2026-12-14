using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class SubscriberMeterSearchApiTests
{
    [Fact]
    public async Task V2_subscriber_search_finds_linked_meter_serial()
    {
        string connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        string httpBase = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        string adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        var parsed = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(parsed.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(parsed.Host == "127.0.0.1" ? 55432 : 5432, parsed.Port);
        Assert.Equal("mdm_test", parsed.Database);

        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime()).Options;
        string suffix = Guid.NewGuid().ToString("N");
        string serial = "98" + new string(suffix.Where(char.IsDigit).Take(10).ToArray()).PadLeft(10, '0');
        long tenantId = 0, unitId = 0, subscriberId = 0, subscriptionId = 0;
        string tenantCode = $"meter-search-{suffix}";

        await using (var db = new WaterMeterDbContext(options))
        {
            await db.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "Meter search E2E tenant", Code = tenantCode,
                Status = TenantStatus.Active, TimeZone = "UTC", CreatedAt = DateTime.UtcNow
            };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
            var model = await db.DeviceModels.SingleAsync(item => item.Code == "electromagnetic-generic-v03");
            var unit = new OperatingUnit { TenantId = tenant.Id, Name = $"Search test {suffix}" };
            db.OperatingUnits.Add(unit);
            await db.SaveChangesAsync();
            unitId = unit.Id;

            var subscriber = new Subscriber
            {
                TenantId = tenant.Id, OperatingUnitId = unitId,
                Name = $"Search subscriber {suffix}", NationalId = "0012345678",
                MessagingPlatform = "بله", MessagingEnabled = false,
                Province = "تهران", City = "تهران"
            };
            db.Subscribers.Add(subscriber);
            await db.SaveChangesAsync();
            subscriberId = subscriber.Id;

            var subscription = new Subscription
            {
                TenantId = tenant.Id, SubscriberId = subscriberId,
                OperatingUnitId = unitId, AccountNumber = $"search-account-{suffix}"
            };
            db.Subscriptions.Add(subscription);
            await db.SaveChangesAsync();
            subscriptionId = subscription.Id;

            db.Devices.Add(new Device
            {
                SerialNumber = serial, Status = (short)DeviceStatus.Active,
                TenantId = tenant.Id, OperatingUnitId = unitId,
                SubscriptionId = subscriptionId, DeviceModelId = model.Id,
                InstallationLatitude = 35.7, InstallationLongitude = 51.4
            });
            await db.SaveChangesAsync();
        }

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(httpBase) };
            client.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
            using var response = await client.GetAsync($"/api/v2/subscribers?search={Uri.EscapeDataString(serial)}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
            var item = json.RootElement.GetProperty("items")[0];
            Assert.Equal(subscriberId, item.GetProperty("id").GetInt64());
            var listedSubscription = Assert.Single(item.GetProperty("subscriptions").EnumerateArray(), subscription =>
                subscription.GetProperty("id").GetInt64() == subscriptionId);
            Assert.Contains(serial, listedSubscription.GetProperty("meterSerialNumbers")
                .EnumerateArray().Select(value => value.GetString()!));

            using var detail = await client.GetAsync($"/api/v2/subscribers/{subscriberId}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var detailJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            var detailSubscription = Assert.Single(detailJson.RootElement.GetProperty("subscriptions").EnumerateArray(),
                subscription => subscription.GetProperty("id").GetInt64() == subscriptionId);
            Assert.Contains(serial, detailSubscription.GetProperty("meterSerialNumbers")
                .EnumerateArray().Select(value => value.GetString()!));

            using var subscriberSummaryResponse = await client.GetAsync("/api/v2/subscribers/summary");
            Assert.Equal(HttpStatusCode.OK, subscriberSummaryResponse.StatusCode);
            Assert.Equal("no-store", subscriberSummaryResponse.Headers.CacheControl?.ToString());
            using var subscriberSummary = JsonDocument.Parse(
                await subscriberSummaryResponse.Content.ReadAsStringAsync());
            Assert.Equal(1, subscriberSummary.RootElement.GetProperty("active").GetInt32());
            Assert.Equal(0, subscriberSummary.RootElement.GetProperty("inactive").GetInt32());
            Assert.Equal(0, subscriberSummary.RootElement.GetProperty("archived").GetInt32());
            Assert.Equal(1, subscriberSummary.RootElement.GetProperty("total").GetInt32());

            using var meterSummaryResponse = await client.GetAsync(
                "/api/v2/meters/summary");
            Assert.Equal(HttpStatusCode.OK, meterSummaryResponse.StatusCode);
            Assert.Equal("no-store", meterSummaryResponse.Headers.CacheControl?.ToString());
            using var meterSummary = JsonDocument.Parse(await meterSummaryResponse.Content.ReadAsStringAsync());
            Assert.Equal(1, meterSummary.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(0, meterSummary.RootElement.GetProperty("stableConnection").GetInt32());
            Assert.Equal(0, meterSummary.RootElement.GetProperty("unstableConnection").GetInt32());
            Assert.Equal(1, meterSummary.RootElement.GetProperty("unknownConnection").GetInt32());
            Assert.Equal(0, meterSummary.RootElement.GetProperty("withAlerts").GetInt32());
            Assert.Equal(45, meterSummary.RootElement.GetProperty("recentWithinMinutes").GetInt32());

            using var filtered = await client.GetAsync(
                $"/api/v2/subscribers?operatingUnitIds={unitId}&provinces={Uri.EscapeDataString("تهران")}" +
                $"&cities={Uri.EscapeDataString("تهران")}&sortBy=createdAt&sortDirection=desc");
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            using var filteredJson = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
            Assert.Equal(1, filteredJson.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(subscriberId, filteredJson.RootElement.GetProperty("items")[0].GetProperty("id").GetInt64());

            using var exactFilters = await client.GetAsync(
                $"/api/v2/subscribers?nationalIds=0012345678&messagingPlatforms={Uri.EscapeDataString("بله")}" +
                "&names=" + Uri.EscapeDataString($"Search subscriber {suffix}") + "&sortBy=identityNumber");
            Assert.Equal(HttpStatusCode.OK, exactFilters.StatusCode);
            using var exactFiltersJson = JsonDocument.Parse(await exactFilters.Content.ReadAsStringAsync());
            Assert.Equal(1, exactFiltersJson.RootElement.GetProperty("total").GetInt32());

            using var meterFilter = await client.GetAsync("/api/v2/meters?hasAlert=false&sortBy=consumption");
            Assert.Equal(HttpStatusCode.OK, meterFilter.StatusCode);
            using var meterFilterJson = JsonDocument.Parse(await meterFilter.Content.ReadAsStringAsync());
            Assert.Contains(meterFilterJson.RootElement.GetProperty("items").EnumerateArray(), item =>
                item.GetProperty("serialNumber").GetString() == serial);

            using var map = await client.GetAsync(
                $"/api/v2/dashboard/map?operatingUnitId={unitId}&south=35&west=51&north=36&east=52");
            Assert.Equal(HttpStatusCode.OK, map.StatusCode);
            using var mapJson = JsonDocument.Parse(await map.Content.ReadAsStringAsync());
            Assert.Equal(1, mapJson.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(serial, mapJson.RootElement.GetProperty("items")[0].GetProperty("serialNumber").GetString());
        }
        finally
        {
            await using var db = new WaterMeterDbContext(options);
            await db.Devices.Where(item => item.SerialNumber == serial).ExecuteDeleteAsync();
            await db.Subscriptions.Where(item => item.Id == subscriptionId).ExecuteDeleteAsync();
            await db.Subscribers.Where(item => item.Id == subscriberId).ExecuteDeleteAsync();
            await db.OperatingUnits.Where(item => item.Id == unitId).ExecuteDeleteAsync();
            await db.Tenants.Where(item => item.Id == tenantId).ExecuteDeleteAsync();
        }
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"{name} must identify the isolated test environment.");
}
