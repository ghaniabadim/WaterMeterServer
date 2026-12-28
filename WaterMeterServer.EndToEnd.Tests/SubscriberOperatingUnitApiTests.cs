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
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        ValidateTestTargets(connectionString, httpBase);

        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime()).Options;
        string suffix = Guid.NewGuid().ToString("N");
        string tenantCode = $"api-hierarchy-{suffix}";
        string childTenantCode = $"api-child-{suffix}";
        string foreignTenantCode = $"api-foreign-{suffix}";
        string userName = $"api-h-{suffix[..12]}";
        const string userPassword = "Abc123!x-Lon";
        long tenantId = 0, childTenantId = 0, foreignTenantId = 0;
        long rootId = 0, childId = 0, leafId = 0, siblingId = 0, archiveUnitId = 0;
        long subscriberId = 0, siblingSubscriberId = 0, paginationSubscriberId = 0, leafSubscriberId = 0,
            userId = 0, registeredUserId = 0;
        var meterSerials = new[] { MakeTestSerial(suffix, 0), MakeTestSerial(suffix, 1), MakeTestSerial(suffix, 2) };
        string registeredUsername = $"reg-{suffix[..12]}";
        const string registeredPassword = "Registration-Password-1!";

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
            var childTenant = new Tenant
            {
                Name = "API child tenant", Code = childTenantCode, ParentId = tenantId,
                Status = TenantStatus.Active, TimeZone = "UTC", CreatedAt = DateTime.UtcNow
            };
            var foreignTenant = new Tenant
            {
                Name = "API unrelated tenant", Code = foreignTenantCode,
                Status = TenantStatus.Active, TimeZone = "UTC", CreatedAt = DateTime.UtcNow
            };
            db.Tenants.AddRange(childTenant, foreignTenant);
            await db.SaveChangesAsync();
            childTenantId = childTenant.Id;
            foreignTenantId = foreignTenant.Id;
        }

        using var admin = new HttpClient { BaseAddress = new Uri(httpBase) };
        try
        {
            admin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);

            var polygon = new
            {
                type = "Polygon",
                coordinates = new[] { new[] { new[] { 51d, 35d }, new[] { 52d, 35d },
                    new[] { 52d, 36d }, new[] { 51d, 35d } } }
            };
            using (var createRoot = await admin.PostAsJsonAsync("/api/v1/operating-units", new
            {
                tenantCode, name = $"ریشه-{suffix}", province = "تهران", city = "تهران",
                boundaryGeoJson = JsonSerializer.Serialize(polygon)
            }))
            {
                Assert.Equal(HttpStatusCode.Created, createRoot.StatusCode);
                using var json = JsonDocument.Parse(await createRoot.Content.ReadAsStringAsync());
                rootId = json.RootElement.GetProperty("id").GetInt64();
            }
            childId = await CreateUnitAsync(admin, tenantCode, "ناحیهٔ یک", rootId);
            siblingId = await CreateUnitAsync(admin, tenantCode, "ناحیهٔ دو", rootId);
            leafId = await CreateUnitAsync(admin, tenantCode, "زیرواحد", childId);
            archiveUnitId = await CreateUnitAsync(admin, tenantCode, $"آرشیو-{suffix}", rootId);
            await CreateMeterAsync(admin, tenantCode, childId, meterSerials[0]);
            await CreateMeterAsync(admin, tenantCode, leafId, meterSerials[1]);
            await CreateMeterAsync(admin, tenantCode, siblingId, meterSerials[2]);

            using (var summaryRequest = new HttpRequestMessage(HttpMethod.Get,
                       "/api/v2/operating-units/summary"))
            {
                summaryRequest.Headers.Add("X-Tenant-Code", tenantCode);
                using var operatingUnitSummary = await admin.SendAsync(summaryRequest);
                Assert.Equal(HttpStatusCode.OK, operatingUnitSummary.StatusCode);
                Assert.Equal("no-store", operatingUnitSummary.Headers.CacheControl?.ToString());
                using var summary = JsonDocument.Parse(await operatingUnitSummary.Content.ReadAsStringAsync());
                Assert.Equal(5, summary.RootElement.GetProperty("operatingUnitCount").GetInt32());
                Assert.Equal(3, summary.RootElement.GetProperty("meterCount").GetInt32());
                Assert.Equal(0, summary.RootElement.GetProperty("stableConnectionMeterCount").GetInt32());
                Assert.Equal(45, summary.RootElement.GetProperty("recentWithinMinutes").GetInt32());
            }

            using (var filteredUnits = await admin.GetAsync(
                       $"/api/v1/operating-units?search={Uri.EscapeDataString(suffix)}&province=تهران&city=تهران"))
            {
                Assert.Equal(HttpStatusCode.OK, filteredUnits.StatusCode);
                using var body = JsonDocument.Parse(await filteredUnits.Content.ReadAsStringAsync());
                Assert.Single(body.RootElement.EnumerateArray());
                Assert.Equal("تهران", body.RootElement[0].GetProperty("province").GetString());
                Assert.Equal("تهران", body.RootElement[0].GetProperty("city").GetString());
                Assert.Equal(0, body.RootElement[0].GetProperty("meterCount").GetInt32());
            }
            using (var archiveUnit = await admin.DeleteAsync($"/api/v1/operating-units/{archiveUnitId}"))
                Assert.Equal(HttpStatusCode.NoContent, archiveUnit.StatusCode);
            using (var archivedUnits = await admin.GetAsync(
                       $"/api/v1/operating-units?archived=true&search={Uri.EscapeDataString(suffix)}"))
            {
                Assert.Equal(HttpStatusCode.OK, archivedUnits.StatusCode);
                using var body = JsonDocument.Parse(await archivedUnits.Content.ReadAsStringAsync());
                Assert.Contains(body.RootElement.EnumerateArray(), item =>
                    item.GetProperty("id").GetInt64() == archiveUnitId && item.GetProperty("isArchived").GetBoolean());
            }
            using (var restoreUnit = await admin.PatchAsJsonAsync($"/api/v2/operating-units/{archiveUnitId}", new { isArchived = false }))
                Assert.Equal(HttpStatusCode.OK, restoreUnit.StatusCode);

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

            var createdSubscriber = await CreateSubscriberAsync(admin, tenantCode, childId, "حساب-یک");
            subscriberId = createdSubscriber.SubscriberId;
            siblingSubscriberId = (await CreateSubscriberAsync(admin, tenantCode, siblingId, "حساب-دو")).SubscriberId;
            paginationSubscriberId = (await CreateSubscriberAsync(admin, tenantCode, childId,
                $"stable-page-{suffix}")).SubscriberId;
            leafSubscriberId = (await CreateSubscriberAsync(admin, tenantCode, leafId,
                $"leaf-account-{suffix}")).SubscriberId;

            using (var firstPage = await admin.GetAsync(
                       $"/api/v1/subscribers?operatingUnitId={childId}&search={Uri.EscapeDataString("مشترک آزمایشی")}&limit=1&offset=0"))
            {
                Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
                using var json = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync());
                Assert.Equal("2", firstPage.Headers.GetValues("X-Total-Count").Single());
                Assert.Equal(Math.Min(subscriberId, paginationSubscriberId), json.RootElement[0].GetProperty("id").GetInt64());
            }
            using (var secondPage = await admin.GetAsync(
                       $"/api/v1/subscribers?operatingUnitId={childId}&search={Uri.EscapeDataString("مشترک آزمایشی")}&limit=1&offset=1"))
            {
                Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
                using var json = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
                Assert.Equal(Math.Max(subscriberId, paginationSubscriberId), json.RootElement[0].GetProperty("id").GetInt64());
            }
            using (var list = await admin.GetAsync($"/api/v1/operating-units?parentId={rootId}"))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                Assert.Equal(3, json.RootElement.GetArrayLength());
            }
            long firstUnitPageId;
            using (var firstUnitPage = await admin.GetAsync(
                       $"/api/v2/operating-units?parentId={rootId}&limit=1&offset=0&sortBy=name"))
            {
                Assert.Equal(HttpStatusCode.OK, firstUnitPage.StatusCode);
                using var json = JsonDocument.Parse(await firstUnitPage.Content.ReadAsStringAsync());
                Assert.Equal(3, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("limit").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("offset").GetInt32());
                var items = json.RootElement.GetProperty("items");
                Assert.Single(items.EnumerateArray());
                Assert.Equal(rootId, items[0].GetProperty("parentId").GetInt64());
                firstUnitPageId = items[0].GetProperty("id").GetInt64();
            }
            using (var secondUnitPage = await admin.GetAsync(
                       $"/api/v2/operating-units?parentId={rootId}&limit=1&offset=1&sortBy=name"))
            {
                Assert.Equal(HttpStatusCode.OK, secondUnitPage.StatusCode);
                using var second = JsonDocument.Parse(await secondUnitPage.Content.ReadAsStringAsync());
                Assert.NotEqual(firstUnitPageId,
                    second.RootElement.GetProperty("items")[0].GetProperty("id").GetInt64());
            }
            using (var childCountFilter = await admin.GetAsync(
                       $"/api/v2/operating-units?parentId={rootId}&minimumChildCount=1&maximumChildCount=1&sortBy=children"))
            {
                Assert.Equal(HttpStatusCode.OK, childCountFilter.StatusCode);
                using var json = JsonDocument.Parse(await childCountFilter.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("items")[0].GetProperty("childCount").GetInt32());
                Assert.Equal(childId, json.RootElement.GetProperty("items")[0].GetProperty("id").GetInt64());
            }
            using (var invalidUnitPage = await admin.GetAsync(
                       $"/api/v2/operating-units?parentId={rootId}&limit=201"))
                Assert.Equal(HttpStatusCode.BadRequest, invalidUnitPage.StatusCode);

            using var createUser = await admin.PostAsJsonAsync("/api/v1/users", new
            {
                username = userName, role = "technician",
                tenantCode, tenantCodes = new[] { tenantCode },
                operatingUnitIds = new[] { childId }, fullName = "کاربر آزمایشی",
                mobilePhone = "09121112222", nationalId = "1234567890", province = "تهران",
                city = "تهران", address = "نشانی آزمایشی", isActive = true
            });
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
            string initialPassword;
            using (var json = JsonDocument.Parse(await createUser.Content.ReadAsStringAsync()))
            {
                userId = json.RootElement.GetProperty("id").GetInt64();
                Assert.True(json.RootElement.GetProperty("mustChangePassword").GetBoolean());
                Assert.True(json.RootElement.GetProperty("isActive").GetBoolean());
                initialPassword = json.RootElement.GetProperty("initialPassword").GetString()!;
                Assert.NotEqual("09121112222", initialPassword);
            }

            using var userClient = new HttpClient { BaseAddress = new Uri(httpBase) };
            using var userLogin = await userClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = userName, password = initialPassword });
            Assert.Equal(HttpStatusCode.OK, userLogin.StatusCode);
            string secondaryToken;
            using (var json = JsonDocument.Parse(await userLogin.Content.ReadAsStringAsync()))
            {
                Assert.True(json.RootElement.GetProperty("mustChangePassword").GetBoolean());
                userClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                    json.RootElement.GetProperty("accessToken").GetString());
            }
            using var secondaryUserClient = new HttpClient { BaseAddress = new Uri(httpBase) };
            using (var secondaryLogin = await secondaryUserClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = userName, password = initialPassword }))
            {
                Assert.Equal(HttpStatusCode.OK, secondaryLogin.StatusCode);
                using var json = JsonDocument.Parse(await secondaryLogin.Content.ReadAsStringAsync());
                secondaryToken = json.RootElement.GetProperty("accessToken").GetString()!;
            }

            using (var blockedRead = await userClient.GetAsync("/api/v1/subscribers"))
                Assert.Equal(HttpStatusCode.Forbidden, blockedRead.StatusCode);
            using (var meBeforeChange = await userClient.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, meBeforeChange.StatusCode);
                using var json = JsonDocument.Parse(await meBeforeChange.Content.ReadAsStringAsync());
                Assert.True(json.RootElement.GetProperty("mustChangePassword").GetBoolean());
            }
            using (var weakPassword = await userClient.PostAsJsonAsync("/api/v1/auth/password",
                new { newPassword = "weakpass" }))
                Assert.Equal(HttpStatusCode.BadRequest, weakPassword.StatusCode);
            using (var sevenCharacterPassword = await userClient.PostAsJsonAsync("/api/v1/auth/password",
                new { newPassword = "Abc123!" }))
                Assert.Equal(HttpStatusCode.BadRequest, sevenCharacterPassword.StatusCode);
            using (var elevenCharacterPassword = await userClient.PostAsJsonAsync("/api/v1/auth/password",
                new { newPassword = "Abc123!xYZ9" }))
                Assert.Equal(HttpStatusCode.BadRequest, elevenCharacterPassword.StatusCode);
            using (var forceChange = await userClient.PostAsJsonAsync("/api/v1/auth/password",
                new { newPassword = userPassword }))
                Assert.Equal(HttpStatusCode.NoContent, forceChange.StatusCode);
            using (var missingCurrentPassword = await userClient.PostAsJsonAsync("/api/v1/auth/password",
                new { newPassword = "Xyz987!q-Lon" }))
                Assert.Equal(HttpStatusCode.Unauthorized, missingCurrentPassword.StatusCode);
            using (var normalPasswordChange = await userClient.PostAsJsonAsync("/api/v1/auth/password",
                new { currentPassword = userPassword, newPassword = "Xyz987!q-Lon" }))
                Assert.Equal(HttpStatusCode.NoContent, normalPasswordChange.StatusCode);
            using (var afterForcedChange = await userClient.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, afterForcedChange.StatusCode);
                using var json = JsonDocument.Parse(await afterForcedChange.Content.ReadAsStringAsync());
                Assert.False(json.RootElement.GetProperty("mustChangePassword").GetBoolean());
            }
            secondaryUserClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", secondaryToken);
            using (var revokedSecondarySession = await secondaryUserClient.GetAsync("/api/v1/auth/me"))
                Assert.Equal(HttpStatusCode.Unauthorized, revokedSecondarySession.StatusCode);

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
                Assert.Contains(json.RootElement.GetProperty("availableTenants").EnumerateArray(),
                    item => item.GetProperty("code").GetString() == childTenantCode);
            }
            using (var activeParentRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/subscribers"))
            {
                activeParentRequest.Headers.Add("X-Operating-Unit-Id", childId.ToString());
                using var activeParentSubscribers = await userClient.SendAsync(activeParentRequest);
                Assert.Equal(HttpStatusCode.OK, activeParentSubscribers.StatusCode);
                Assert.Equal("3", activeParentSubscribers.Headers.GetValues("X-Total-Count").Single());
                using var json = JsonDocument.Parse(await activeParentSubscribers.Content.ReadAsStringAsync());
                var visibleSubscribers = json.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("id").GetInt64()).ToArray();
                Assert.Contains(subscriberId, visibleSubscribers);
                Assert.Contains(paginationSubscriberId, visibleSubscribers);
                Assert.Contains(leafSubscriberId, visibleSubscribers);
                Assert.DoesNotContain(siblingSubscriberId, visibleSubscribers);
            }
            using (var activeMeterRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/meters?limit=200"))
            {
                activeMeterRequest.Headers.Add("X-Operating-Unit-Id", childId.ToString());
                using var activeMeters = await userClient.SendAsync(activeMeterRequest);
                Assert.True(activeMeters.IsSuccessStatusCode,
                    await activeMeters.Content.ReadAsStringAsync());
                using var json = JsonDocument.Parse(await activeMeters.Content.ReadAsStringAsync());
                Assert.Equal(2, json.RootElement.GetProperty("total").GetInt32());
                var visibleSerials = json.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => item.GetProperty("serialNumber").GetString()).ToArray();
                Assert.Contains(meterSerials[0], visibleSerials);
                Assert.Contains(meterSerials[1], visibleSerials);
                Assert.DoesNotContain(meterSerials[2], visibleSerials);
            }
            using (var scopedSummaryRequest = new HttpRequestMessage(HttpMethod.Get,
                       "/api/v2/operating-units/summary"))
            {
                scopedSummaryRequest.Headers.Add("X-Operating-Unit-Id", childId.ToString());
                using var scopedSummary = await userClient.SendAsync(scopedSummaryRequest);
                Assert.Equal(HttpStatusCode.OK, scopedSummary.StatusCode);
                using var json = JsonDocument.Parse(await scopedSummary.Content.ReadAsStringAsync());
                Assert.Equal(2, json.RootElement.GetProperty("operatingUnitCount").GetInt32());
                Assert.Equal(2, json.RootElement.GetProperty("meterCount").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("stableConnectionMeterCount").GetInt32());
            }
            using (var activeDashboardRequest = new HttpRequestMessage(HttpMethod.Get,
                       "/api/v1/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                       "&granularity=daily"))
            {
                activeDashboardRequest.Headers.Add("X-Operating-Unit-Id", childId.ToString());
                using var dashboard = await userClient.SendAsync(activeDashboardRequest);
                Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
                using var json = JsonDocument.Parse(await dashboard.Content.ReadAsStringAsync());
                Assert.Equal(childId, json.RootElement.GetProperty("operatingUnitId").GetInt64());
                Assert.Equal(2, json.RootElement.GetProperty("totalMeters").GetInt32());
            }
            using (var childContextRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
            {
                childContextRequest.Headers.Add("X-Tenant-Code", childTenantCode);
                using var childContext = await userClient.SendAsync(childContextRequest);
                Assert.Equal(HttpStatusCode.OK, childContext.StatusCode);
                using var json = JsonDocument.Parse(await childContext.Content.ReadAsStringAsync());
                Assert.Equal(childTenantCode, json.RootElement.GetProperty("tenant").GetProperty("code").GetString());
            }
            using (var foreignContextRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
            {
                foreignContextRequest.Headers.Add("X-Tenant-Code", foreignTenantCode);
                using var foreignContext = await userClient.SendAsync(foreignContextRequest);
                Assert.Equal(HttpStatusCode.Forbidden, foreignContext.StatusCode);
            }
            using (var profileUpdate = await userClient.PutAsJsonAsync("/api/v1/auth/profile", new
            {
                fullName = "کاربر ویرایش‌شده", mobilePhone = "09123334444",
                nationalId = "1234567890", province = "البرز", city = "کرج", address = "نشانی جدید"
            }))
                Assert.Equal(HttpStatusCode.Conflict, profileUpdate.StatusCode);
            using (var profileUpdate = await userClient.PutAsJsonAsync("/api/v1/auth/profile", new
            {
                fullName = "کاربر ویرایش‌شده", mobilePhone = "09121112222",
                nationalId = "1234567890", province = "البرز", city = "کرج", address = "نشانی جدید"
            }))
            {
                Assert.Equal(HttpStatusCode.OK, profileUpdate.StatusCode);
                using var json = JsonDocument.Parse(await profileUpdate.Content.ReadAsStringAsync());
                Assert.Equal("کاربر ویرایش‌شده", json.RootElement.GetProperty("fullName").GetString());
            }
            using (var partialProfileUpdate = await userClient.PatchAsJsonAsync("/api/v2/users/me", new { province = "تهران", city = "تهران" }))
                Assert.Equal(HttpStatusCode.OK, partialProfileUpdate.StatusCode);
            using (var canonicalMe = await userClient.GetAsync("/api/v2/users/me"))
            {
                Assert.Equal(HttpStatusCode.OK, canonicalMe.StatusCode);
                using var json = JsonDocument.Parse(await canonicalMe.Content.ReadAsStringAsync());
                Assert.Equal("کاربر ویرایش‌شده", json.RootElement.GetProperty("fullName").GetString());
                Assert.Equal("تهران", json.RootElement.GetProperty("city").GetString());
            }
            using (var updatedMe = await userClient.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, updatedMe.StatusCode);
                using var json = JsonDocument.Parse(await updatedMe.Content.ReadAsStringAsync());
                Assert.Equal("09121112222", json.RootElement.GetProperty("mobilePhone").GetString());
                Assert.Equal("تهران", json.RootElement.GetProperty("city").GetString());
            }
            using (var subscribers = await userClient.GetAsync("/api/v1/subscribers"))
            {
                Assert.Equal(HttpStatusCode.OK, subscribers.StatusCode);
                Assert.Equal("3", subscribers.Headers.GetValues("X-Total-Count").Single());
                using var json = JsonDocument.Parse(await subscribers.Content.ReadAsStringAsync());
                Assert.Equal(new[] { subscriberId, paginationSubscriberId, leafSubscriberId }.OrderBy(id => id).ToArray(), json.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("id").GetInt64()).ToArray());
            }
            using (var v2Subscribers = await userClient.GetAsync("/api/v2/subscribers?limit=2&offset=0"))
            {
                Assert.Equal(HttpStatusCode.OK, v2Subscribers.StatusCode);
                using var json = JsonDocument.Parse(await v2Subscribers.Content.ReadAsStringAsync());
                Assert.Equal(3, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(2, json.RootElement.GetProperty("limit").GetInt32());
                Assert.Equal(2, json.RootElement.GetProperty("items").GetArrayLength());
            }
            using (var foreignSubscriber = await userClient.GetAsync($"/api/v1/subscribers/{siblingSubscriberId}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignSubscriber.StatusCode);
            using (var invalidContext = new HttpRequestMessage(HttpMethod.Get, "/api/v1/subscribers"))
            {
                invalidContext.Headers.Add("X-Operating-Unit-Id", siblingId.ToString());
                using var denied = await userClient.SendAsync(invalidContext);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }
            using (var invalidV2Context = new HttpRequestMessage(HttpMethod.Get, "/api/v2/subscribers"))
            {
                invalidV2Context.Headers.Add("X-Operating-Unit-Id", siblingId.ToString());
                using var denied = await userClient.SendAsync(invalidV2Context);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                Assert.Equal("application/problem+json", denied.Content.Headers.ContentType?.MediaType);
                using var problem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
                Assert.Equal("forbidden", problem.RootElement.GetProperty("code").GetString());
                Assert.Equal(403, problem.RootElement.GetProperty("status").GetInt32());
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

            const string resetPassword = "Administrator-Reset-Password-1!";
            using (var passwordReset = await admin.PostAsJsonAsync($"/api/v1/users/{userId}/password",
                new { password = resetPassword }))
                Assert.Equal(HttpStatusCode.NoContent, passwordReset.StatusCode);
            using (var revokedAfterReset = await userClient.GetAsync("/api/v1/auth/me"))
                Assert.Equal(HttpStatusCode.Unauthorized, revokedAfterReset.StatusCode);
            using var resetUserClient = new HttpClient { BaseAddress = new Uri(httpBase) };
            using (var resetLogin = await resetUserClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = userName, password = resetPassword }))
            {
                Assert.Equal(HttpStatusCode.OK, resetLogin.StatusCode);
                using var json = JsonDocument.Parse(await resetLogin.Content.ReadAsStringAsync());
                Assert.True(json.RootElement.GetProperty("mustChangePassword").GetBoolean());
                resetUserClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                    json.RootElement.GetProperty("accessToken").GetString());
            }
            using (var resetGate = await resetUserClient.GetAsync("/api/v1/subscribers"))
                Assert.Equal(HttpStatusCode.Forbidden, resetGate.StatusCode);

            using var registrationClient = new HttpClient { BaseAddress = new Uri(httpBase) };
            using (var registration = await registrationClient.PostAsJsonAsync("/api/v1/auth/register", new
            {
                username = registeredUsername, password = registeredPassword,
                fullName = "ثبت‌نام آزمایشی", mobilePhone = "09124445555", tenantCode
            }))
            {
                Assert.Equal(HttpStatusCode.Accepted, registration.StatusCode);
                using var body = JsonDocument.Parse(await registration.Content.ReadAsStringAsync());
                registeredUserId = body.RootElement.GetProperty("id").GetInt64();
            }
            using (var deniedPendingLogin = await registrationClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = registeredUsername, password = registeredPassword }))
                Assert.Equal(HttpStatusCode.Unauthorized, deniedPendingLogin.StatusCode);
            using (var pendingUsers = await admin.GetAsync(
                $"/api/v1/users?pendingReview=true&search={Uri.EscapeDataString(registeredUsername)}"))
            {
                Assert.Equal(HttpStatusCode.OK, pendingUsers.StatusCode);
                Assert.Equal("1", pendingUsers.Headers.GetValues("X-Total-Count").Single());
                using var body = JsonDocument.Parse(await pendingUsers.Content.ReadAsStringAsync());
                Assert.False(body.RootElement[0].GetProperty("isActive").GetBoolean());
                Assert.True(body.RootElement[0].GetProperty("isPendingReview").GetBoolean());
                Assert.False(body.RootElement[0].GetProperty("isArchived").GetBoolean());
            }
            using (var review = await admin.PostAsJsonAsync($"/api/v1/users/{registeredUserId}/review", new
            {
                decision = "approve", role = "technician", operatingUnitIds = new[] { childId }
            }))
                Assert.Equal(HttpStatusCode.OK, review.StatusCode);
            using (var approvedLogin = await registrationClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = registeredUsername, password = registeredPassword }))
                Assert.Equal(HttpStatusCode.OK, approvedLogin.StatusCode);
            using (var archiveUser = await admin.DeleteAsync($"/api/v1/users/{registeredUserId}"))
                Assert.Equal(HttpStatusCode.OK, archiveUser.StatusCode);
            using (var deniedArchivedLogin = await registrationClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = registeredUsername, password = registeredPassword }))
                Assert.Equal(HttpStatusCode.Unauthorized, deniedArchivedLogin.StatusCode);
            using (var restoreUser = await admin.PostAsync($"/api/v1/users/{registeredUserId}/restore", null))
                Assert.Equal(HttpStatusCode.OK, restoreUser.StatusCode);
            using (var restoredLogin = await registrationClient.PostAsJsonAsync("/api/v1/auth/login",
                new { username = registeredUsername, password = registeredPassword }))
                Assert.Equal(HttpStatusCode.OK, restoredLogin.StatusCode);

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
            using (var restore = await admin.PatchAsJsonAsync($"/api/v2/subscribers/{subscriberId}", new { isArchived = false }))
                Assert.Equal(HttpStatusCode.NoContent, restore.StatusCode);
            using (var activeAgain = await admin.GetAsync($"/api/v1/subscribers/{subscriberId}"))
                Assert.Equal(HttpStatusCode.OK, activeAgain.StatusCode);

            using (var assignCreatedSubscription = await admin.PutAsJsonAsync(
                       $"/api/v2/meters/{meterSerials[0]}/assignment", new
                       {
                           subscriptionId = createdSubscriber.SubscriptionId, operatingUnitId = childId,
                           installationLatitude = 35.7, installationLongitude = 51.4,
                           installationAddress = "نشانی آزمون"
                       }))
                Assert.Equal(HttpStatusCode.OK, assignCreatedSubscription.StatusCode);
            using (var subscriberWithMeter = await admin.GetAsync($"/api/v2/subscribers/{subscriberId}"))
            {
                Assert.Equal(HttpStatusCode.OK, subscriberWithMeter.StatusCode);
                using var json = JsonDocument.Parse(await subscriberWithMeter.Content.ReadAsStringAsync());
                var subscription = Assert.Single(json.RootElement.GetProperty("subscriptions").EnumerateArray());
                Assert.Equal("حساب-یک", subscription.GetProperty("accountNumber").GetString());
                Assert.Contains(meterSerials[0], subscription.GetProperty("meterSerialNumbers")
                    .EnumerateArray().Select(value => value.GetString()!));
            }
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(options);
            await cleanup.ApiUserSessions.Where(item => item.User.Username == userName).ExecuteDeleteAsync();
            await cleanup.ApiUserSessions.Where(item => item.User.Username == registeredUsername).ExecuteDeleteAsync();
            await cleanup.ApiUsers.Where(item => item.Username == userName).ExecuteDeleteAsync();
            await cleanup.ApiUsers.Where(item => item.Username == registeredUsername).ExecuteDeleteAsync();
            await cleanup.Devices.Where(item => meterSerials.Contains(item.SerialNumber)).ExecuteDeleteAsync();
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
            await cleanup.Tenants.Where(item => item.Id == childTenantId || item.Id == foreignTenantId)
                .ExecuteDeleteAsync();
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

    private static async Task<(long SubscriberId, long SubscriptionId)> CreateSubscriberAsync(
        HttpClient admin, string tenantCode, long operatingUnitId,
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
        var subscription = Assert.Single(json.RootElement.GetProperty("subscriptions").EnumerateArray());
        Assert.Equal(accountNumber, subscription.GetProperty("accountNumber").GetString());
        return (json.RootElement.GetProperty("id").GetInt64(), subscription.GetProperty("id").GetInt64());
    }

    private static async Task CreateMeterAsync(HttpClient admin, string tenantCode, long operatingUnitId,
        string serialNumber)
    {
        using var response = await admin.PostAsJsonAsync("/api/v1/meters", new
        {
            serialNumber, tenantCode, operatingUnitId, modelCode = "electromagnetic-generic-v03",
            communicationModuleCode = "4g", simPhoneNumber = "09123456789"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static string MakeTestSerial(string suffix, int index)
    {
        string digits = new(suffix.Where(char.IsDigit).ToArray());
        digits = digits.PadLeft(10, '0');
        return $"9{digits[^10..]}{index}";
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
