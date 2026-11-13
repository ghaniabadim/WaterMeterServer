using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class SubscriberOperatingUnitApiTests
{
    [Fact]
    public async Task Operating_units_subscribers_and_membership_scopes_are_tenant_isolated()
    {
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var httpBase = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var adminUsername = RequiredEnvironment("TEST_WORKER_USERNAME");
        var adminPassword = RequiredEnvironment("TEST_WORKER_PASSWORD");
        ValidateTestTargets(connectionString, httpBase);

        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime()).Options;
        string suffix = Guid.NewGuid().ToString("N");
        string tenantCode = $"api-hierarchy-{suffix}";
        string userName = $"api-hierarchy-{suffix}";
        const string userPassword = "test-hierarchy-user-password-1";
        long tenantId = 0, rootId = 0, childId = 0, leafId = 0, siblingId = 0;
        long subscriberId = 0, siblingSubscriberId = 0, userId = 0;

        await using (var db = new WaterMeterDbContext(options))
        {
            await db.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "API hierarchy test tenant", Code = tenantCode,
                Status = TenantStatus.Active, TimeZone = "UTC", CreatedAt = DateTime.UtcNow
            };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
        }

        using var admin = new HttpClient { BaseAddress = new Uri(httpBase) };
        try
        {
            using var login = await admin.PostAsJsonAsync("/api/v1/auth/login",
                new { username = adminUsername, password = adminPassword });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            using var loginJson = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                loginJson.RootElement.GetProperty("accessToken").GetString());

            var polygon = new
            {
                type = "Polygon",
                coordinates = new[] { new[] { new[] { 51d, 35d }, new[] { 52d, 35d },
                    new[] { 52d, 36d }, new[] { 51d, 35d } } }
            };
            using (var createRoot = await admin.PostAsJsonAsync("/api/v1/operating-units", new
            {
                tenantCode, name = "ریشه", boundaryGeoJson = JsonSerializer.Serialize(polygon)
            }))
            {
                Assert.Equal(HttpStatusCode.Created, createRoot.StatusCode);
                using var json = JsonDocument.Parse(await createRoot.Content.ReadAsStringAsync());
                rootId = json.RootElement.GetProperty("id").GetInt64();
            }
            childId = await CreateUnitAsync(admin, tenantCode, "ناحیهٔ یک", rootId);
            siblingId = await CreateUnitAsync(admin, tenantCode, "ناحیهٔ دو", rootId);
            leafId = await CreateUnitAsync(admin, tenantCode, "زیرواحد", childId);

            using (var invalidPolygon = await admin.PutAsJsonAsync($"/api/v1/operating-units/{childId}", new
            {
                name = "ناحیهٔ یک", parentId = rootId, boundaryGeoJson = "{not-json}"
            }))
                Assert.Equal(HttpStatusCode.BadRequest, invalidPolygon.StatusCode);
            using (var cycle = await admin.PutAsJsonAsync($"/api/v1/operating-units/{rootId}", new
            {
                name = "ریشه", parentId = leafId
            }))
                Assert.Equal(HttpStatusCode.BadRequest, cycle.StatusCode);

            subscriberId = await CreateSubscriberAsync(admin, tenantCode, childId, "حساب-یک");
            siblingSubscriberId = await CreateSubscriberAsync(admin, tenantCode, siblingId, "حساب-دو");
            using (var list = await admin.GetAsync($"/api/v1/operating-units?parentId={rootId}"))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                Assert.Equal(2, json.RootElement.GetArrayLength());
            }

            using var createUser = await admin.PostAsJsonAsync("/api/v1/users", new
            {
                username = userName, password = userPassword, role = "TenantOperator",
                tenantCode, operatingUnitIds = new[] { childId }, fullName = "کاربر آزمایشی",
                mobilePhone = "09121112222", nationalId = "1234567890", province = "تهران",
                city = "تهران", address = "نشانی آزمایشی"
            });
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
            using (var json = JsonDocument.Parse(await createUser.Content.ReadAsStringAsync()))
                userId = json.RootElement.GetProperty("id").GetInt64();

            using var userClient = new HttpClient { BaseAddress = new Uri(httpBase) };
            using var userLogin = await userClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = userName, password = userPassword });
            Assert.Equal(HttpStatusCode.OK, userLogin.StatusCode);
            using (var json = JsonDocument.Parse(await userLogin.Content.ReadAsStringAsync()))
                userClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                    json.RootElement.GetProperty("accessToken").GetString());

            using (var me = await userClient.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, me.StatusCode);
                using var json = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
                Assert.Equal("کاربر آزمایشی", json.RootElement.GetProperty("fullName").GetString());
                Assert.Equal("09121112222", json.RootElement.GetProperty("mobilePhone").GetString());
                var allowed = json.RootElement.GetProperty("operatingUnits").EnumerateArray()
                    .Select(item => item.GetProperty("id").GetInt64()).ToArray();
                Assert.Contains(childId, allowed);
                Assert.Contains(leafId, allowed);
                Assert.DoesNotContain(siblingId, allowed);
            }
            using (var profileUpdate = await userClient.PutAsJsonAsync("/api/v1/auth/profile", new
            {
                fullName = "کاربر ویرایش‌شده", mobilePhone = "09123334444",
                nationalId = "1234567890", province = "البرز", city = "کرج", address = "نشانی جدید"
            }))
            {
                Assert.Equal(HttpStatusCode.OK, profileUpdate.StatusCode);
                using var json = JsonDocument.Parse(await profileUpdate.Content.ReadAsStringAsync());
                Assert.Equal("کاربر ویرایش‌شده", json.RootElement.GetProperty("fullName").GetString());
            }
            using (var updatedMe = await userClient.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, updatedMe.StatusCode);
                using var json = JsonDocument.Parse(await updatedMe.Content.ReadAsStringAsync());
                Assert.Equal("09123334444", json.RootElement.GetProperty("mobilePhone").GetString());
                Assert.Equal("کرج", json.RootElement.GetProperty("city").GetString());
            }
            using (var subscribers = await userClient.GetAsync("/api/v1/subscribers"))
            {
                Assert.Equal(HttpStatusCode.OK, subscribers.StatusCode);
                Assert.Equal("1", subscribers.Headers.GetValues("X-Total-Count").Single());
                using var json = JsonDocument.Parse(await subscribers.Content.ReadAsStringAsync());
                Assert.Equal(new[] { subscriberId }, json.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("id").GetInt64()).ToArray());
            }
            using (var foreignSubscriber = await userClient.GetAsync($"/api/v1/subscribers/{siblingSubscriberId}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignSubscriber.StatusCode);
            using (var invalidContext = new HttpRequestMessage(HttpMethod.Get, "/api/v1/subscribers"))
            {
                invalidContext.Headers.Add("X-Operating-Unit-Id", siblingId.ToString());
                using var denied = await userClient.SendAsync(invalidContext);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }
            using (var scopedUnits = await userClient.GetAsync("/api/v1/operating-units"))
            {
                Assert.Equal(HttpStatusCode.OK, scopedUnits.StatusCode);
                using var json = JsonDocument.Parse(await scopedUnits.Content.ReadAsStringAsync());
                var visible = json.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("id").GetInt64()).ToArray();
                Assert.Contains(childId, visible);
                Assert.DoesNotContain(siblingId, visible);
            }

            using (var archive = await admin.DeleteAsync($"/api/v1/subscribers/{subscriberId}"))
                Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
            using (var archived = await admin.GetAsync($"/api/v1/subscribers?archived=true&search={Uri.EscapeDataString("حساب-یک")}"))
            {
                Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
                Assert.Equal("1", archived.Headers.GetValues("X-Total-Count").Single());
                using var json = JsonDocument.Parse(await archived.Content.ReadAsStringAsync());
                Assert.Equal(subscriberId, json.RootElement[0].GetProperty("id").GetInt64());
                Assert.Equal("0215550000", json.RootElement[0].GetProperty("landlinePhone").GetString());
                Assert.Equal("09125550000", json.RootElement[0].GetProperty("mobilePhone").GetString());
                Assert.Equal("bale", json.RootElement[0].GetProperty("messagingPlatform").GetString());
            }
            using (var restore = await admin.PostAsync($"/api/v1/subscribers/{subscriberId}/restore", null))
                Assert.Equal(HttpStatusCode.NoContent, restore.StatusCode);
            using (var activeAgain = await admin.GetAsync($"/api/v1/subscribers/{subscriberId}"))
                Assert.Equal(HttpStatusCode.OK, activeAgain.StatusCode);
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(options);
            await cleanup.ApiUserSessions.Where(item => item.User.Username == userName).ExecuteDeleteAsync();
            await cleanup.ApiUsers.Where(item => item.Username == userName).ExecuteDeleteAsync();
            await cleanup.Subscriptions.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
            await cleanup.Subscribers.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
            var unitIds = await cleanup.OperatingUnits.Where(item => item.TenantId == tenantId)
                .Select(item => new { item.Id, item.ParentId }).ToListAsync();
            var remaining = unitIds.Select(item => item.Id).ToHashSet();
            while (remaining.Count > 0)
            {
                var leaves = unitIds.Where(item => remaining.Contains(item.Id) &&
                    !unitIds.Any(child => remaining.Contains(child.Id) && child.ParentId == item.Id))
                    .Select(item => item.Id).ToArray();
                Assert.NotEmpty(leaves);
                await cleanup.OperatingUnits.Where(item => leaves.Contains(item.Id)).ExecuteDeleteAsync();
                remaining.ExceptWith(leaves);
            }
            await cleanup.Tenants.Where(item => item.Id == tenantId).ExecuteDeleteAsync();
        }
    }

    private static async Task<long> CreateUnitAsync(HttpClient admin, string tenantCode, string name, long parentId)
    {
        using var response = await admin.PostAsJsonAsync("/api/v1/operating-units",
            new { tenantCode, name, parentId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetInt64();
    }

    private static async Task<long> CreateSubscriberAsync(HttpClient admin, string tenantCode, long operatingUnitId,
        string accountNumber)
    {
        using var response = await admin.PostAsJsonAsync("/api/v1/subscribers", new
        {
            name = "مشترک آزمایشی", phone = "09120000000", messagingEnabled = true,
            landlinePhone = "0215550000", mobilePhone = "09125550000", messagingPlatform = "bale",
            province = "تهران", city = "تهران", tenantCode, operatingUnitId,
            subscriptions = new[] { new { accountNumber, isActive = true, operatingUnitId } }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetInt64();
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"{name} must identify the isolated test environment.");

    private static void ValidateTestTargets(string connectionString, string httpBase)
    {
        var parsed = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(parsed.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(parsed.Host == "127.0.0.1" ? 55432 : 5432, parsed.Port);
        Assert.Equal("mdm_test", parsed.Database);
        Assert.Equal("mdm_test", parsed.Username);
        Assert.Equal("mdm_test_only_password", parsed.Password);
        var uri = new Uri(httpBase);
        Assert.Contains(uri.Host, new[] { "127.0.0.1", "localhost", "worker-test" });
        Assert.Contains(uri.Port, new[] { 5080, 25080, 25081 });
    }
}
