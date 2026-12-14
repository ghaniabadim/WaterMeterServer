using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class UserManagementScopeApiTests
{
    [Fact]
    public async Task Users_manage_permission_is_limited_to_assigned_tenants_and_operating_units()
    {
        var baseUrl = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        string suffix = Guid.NewGuid().ToString("N");
        string roleCode = $"user-manager-{suffix[..10]}";
        string managedRoleCode = $"managed-user-{suffix[..10]}";
        string managerUsername = $"umgr-{suffix[..10]}";
        string inScopeUsername = $"inside-{suffix[..10]}";
        string outOfUnitUsername = $"unitout-{suffix[..10]}";
        string outOfTenantUsername = $"tenantout-{suffix[..10]}";
        string pendingUsername = $"pending-{suffix[..10]}";
        string badApprovalUsername = $"badappr-{suffix[..10]}";
        string managerPhone = MobilePhone();
        string managerNationalId = (DateTime.UtcNow.Ticks % 10_000_000_000L).ToString("D10");
        string inScopePhone = MobilePhone();
        string outOfUnitPhone = MobilePhone();
        string outOfTenantPhone = MobilePhone();
        string pendingPhone = MobilePhone();
        string badApprovalPhone = MobilePhone();
        const string registrationPassword = "Pending-Registration-1!";
        const string managerPassword = "Scoped-Manager-Password-1!";
        long roleId = 0;
        long managedRoleId = 0;
        long tenantId = 0;
        long otherTenantId = 0;
        long allowedUnitId = 0;
        long otherUnitId = 0;
        long otherTenantUnitId = 0;
        long managerId = 0;
        long inScopeUserId = 0;
        long outOfUnitUserId = 0;
        long outOfTenantUserId = 0;
        long pendingUserId = 0;
        long badApprovalUserId = 0;

        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(connection.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(connection.Host == "127.0.0.1" ? 55432 : 5432, connection.Port);
        Assert.Equal("mdm_test", connection.Database);
        Assert.Equal("mdm_test", connection.Username);
        Assert.Equal("mdm_test_only_password", connection.Password);
        var dbOptions = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, options => options.UseNodaTime()).Options;

        string tenantCode = $"user-scope-{suffix[..12]}";
        string otherTenantCode = $"outside-scope-{suffix[..12]}";
        await using (var db = new WaterMeterDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "Scoped user manager tenant",
                Code = tenantCode,
                Status = TenantStatus.Active,
                TimeZone = "UTC",
                CreatedAt = DateTime.UtcNow
            };
            var otherTenant = new Tenant
            {
                Name = "Out of scope user manager tenant",
                Code = otherTenantCode,
                Status = TenantStatus.Active,
                TimeZone = "UTC",
                CreatedAt = DateTime.UtcNow
            };
            db.Tenants.AddRange(tenant, otherTenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
            otherTenantId = otherTenant.Id;

            var allowedUnit = new OperatingUnit { TenantId = tenantId, Name = "Allowed manager region" };
            var otherUnit = new OperatingUnit { TenantId = tenantId, Name = "Unassigned manager region" };
            var otherTenantUnit = new OperatingUnit { TenantId = otherTenantId, Name = "Other tenant region" };
            db.OperatingUnits.AddRange(allowedUnit, otherUnit, otherTenantUnit);
            await db.SaveChangesAsync();
            allowedUnitId = allowedUnit.Id;
            otherUnitId = otherUnit.Id;
            otherTenantUnitId = otherTenantUnit.Id;
        }

        using var admin = new HttpClient { BaseAddress = new Uri(baseUrl) };
        admin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
        try
        {
            using (var roleResponse = await admin.PostAsJsonAsync("/api/v2/roles", new
                   {
                       code = roleCode,
                       name = "Scoped user manager",
                       permissions = new[] { "users.manage" }
                   }))
            {
                Assert.Equal(HttpStatusCode.Created, roleResponse.StatusCode);
                using var roleJson = JsonDocument.Parse(await roleResponse.Content.ReadAsStringAsync());
                roleId = roleJson.RootElement.GetProperty("id").GetInt64();
            }
            using (var managedRoleResponse = await admin.PostAsJsonAsync("/api/v2/roles", new
                   {
                       code = managedRoleCode,
                       name = "Scoped managed user",
                       permissions = Array.Empty<string>()
                   }))
            {
                Assert.Equal(HttpStatusCode.Created, managedRoleResponse.StatusCode);
                using var roleJson = JsonDocument.Parse(await managedRoleResponse.Content.ReadAsStringAsync());
                managedRoleId = roleJson.RootElement.GetProperty("id").GetInt64();
            }

            using (var managerResponse = await admin.PostAsJsonAsync("/api/v2/users", new
                   {
                       username = managerUsername,
                       role = roleCode,
                       tenantCode,
                       tenantCodes = new[] { tenantCode },
                       operatingUnitIds = new[] { allowedUnitId },
                       fullName = "Scoped user manager",
                       nationalId = managerNationalId,
                       mobilePhone = managerPhone,
                       isActive = true
                   }))
            {
                Assert.Equal(HttpStatusCode.Created, managerResponse.StatusCode);
                using var managerJson = JsonDocument.Parse(await managerResponse.Content.ReadAsStringAsync());
                managerId = managerJson.RootElement.GetProperty("id").GetInt64();
                Assert.Equal($"/api/v2/users/{managerId}", managerResponse.Headers.Location?.OriginalString);
                var initialPassword = managerJson.RootElement.GetProperty("initialPassword").GetString();
                Assert.False(string.IsNullOrWhiteSpace(initialPassword));

                using var login = await admin.PostAsJsonAsync("/api/v2/auth/login",
                    new { username = managerUsername, password = initialPassword });
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);

                using (var nationalIdLogin = await admin.PostAsJsonAsync("/api/v2/auth/login",
                           new { identifier = managerNationalId, password = initialPassword }))
                    Assert.Equal(HttpStatusCode.OK, nationalIdLogin.StatusCode);
                using (var mobileLogin = await admin.PostAsJsonAsync("/api/v2/auth/login",
                           new { identifier = managerPhone, password = initialPassword }))
                    Assert.Equal(HttpStatusCode.OK, mobileLogin.StatusCode);
                string persianNationalId = new(managerNationalId.Select(digit => "۰۱۲۳۴۵۶۷۸۹"[digit - '0']).ToArray());
                using (var persianNationalIdLogin = await admin.PostAsJsonAsync("/api/v2/auth/login",
                           new { identifier = persianNationalId, password = initialPassword }))
                    Assert.Equal(HttpStatusCode.OK, persianNationalIdLogin.StatusCode);

                using var loginJson = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
                using var manager = new HttpClient { BaseAddress = new Uri(baseUrl) };
                manager.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                    "Bearer", loginJson.RootElement.GetProperty("accessToken").GetString());
                using (var identity = await manager.GetAsync("/api/v2/auth/me"))
                {
                    Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
                    using var identityJson = JsonDocument.Parse(await identity.Content.ReadAsStringAsync());
                    var permissions = identityJson.RootElement.GetProperty("permissions").EnumerateArray()
                        .Select(permission => permission.GetString()).ToArray();
                    Assert.Contains("users.manage", permissions);
                    Assert.DoesNotContain("data.read", permissions);
                }
                using (var changePassword = await manager.PostAsJsonAsync("/api/v2/auth/password",
                           new { newPassword = managerPassword }))
                    Assert.Equal(HttpStatusCode.NoContent, changePassword.StatusCode);

                using (var createInScope = await manager.PostAsJsonAsync("/api/v2/users", new
                       {
                           username = inScopeUsername,
                           role = managedRoleCode,
                           tenantCode,
                           tenantCodes = new[] { tenantCode },
                           operatingUnitIds = new[] { allowedUnitId },
                           fullName = "In scope customer",
                           nationalId = managerNationalId,
                           mobilePhone = inScopePhone,
                           isActive = true
                       }))
                {
                    Assert.Equal(HttpStatusCode.Created, createInScope.StatusCode);
                    using var userJson = JsonDocument.Parse(await createInScope.Content.ReadAsStringAsync());
                    inScopeUserId = userJson.RootElement.GetProperty("id").GetInt64();
                }
                using (var ambiguousNationalIdLogin = await admin.PostAsJsonAsync("/api/v2/auth/login",
                           new { identifier = managerNationalId, password = initialPassword }))
                    Assert.Equal(HttpStatusCode.Unauthorized, ambiguousNationalIdLogin.StatusCode);

                using (var createOutOfUnit = await manager.PostAsJsonAsync("/api/v2/users", new
                       {
                           username = outOfUnitUsername,
                           role = managedRoleCode,
                           tenantCode,
                           tenantCodes = new[] { tenantCode },
                           operatingUnitIds = new[] { otherUnitId },
                           fullName = "Out of unit customer",
                           mobilePhone = outOfUnitPhone,
                           isActive = true
                       }))
                    Assert.Equal(HttpStatusCode.Forbidden, createOutOfUnit.StatusCode);

                using (var createOutOfTenant = await manager.PostAsJsonAsync("/api/v2/users", new
                       {
                           username = outOfTenantUsername,
                           role = managedRoleCode,
                           tenantCode = otherTenantCode,
                           tenantCodes = new[] { otherTenantCode },
                           operatingUnitIds = new[] { otherTenantUnitId },
                           fullName = "Out of tenant customer",
                           mobilePhone = outOfTenantPhone,
                           isActive = true
                       }))
                    Assert.Equal(HttpStatusCode.Forbidden, createOutOfTenant.StatusCode);

                using (var elevateToAdmin = await manager.PostAsJsonAsync("/api/v2/users", new
                       {
                           username = $"elevate-{suffix[..10]}",
                           role = "admin",
                           fullName = "Forbidden administrator",
                           mobilePhone = MobilePhone(),
                           isActive = true
                       }))
                    Assert.Equal(HttpStatusCode.Forbidden, elevateToAdmin.StatusCode);

                using (var createOutsideUnitAsAdmin = await admin.PostAsJsonAsync("/api/v2/users", new
                       {
                           username = outOfUnitUsername,
                           role = managedRoleCode,
                           tenantCode,
                           tenantCodes = new[] { tenantCode },
                           operatingUnitIds = new[] { otherUnitId },
                           fullName = "Out of unit customer",
                           mobilePhone = outOfUnitPhone,
                           isActive = true
                       }))
                {
                    Assert.Equal(HttpStatusCode.Created, createOutsideUnitAsAdmin.StatusCode);
                    using var outsideJson = JsonDocument.Parse(await createOutsideUnitAsAdmin.Content.ReadAsStringAsync());
                    outOfUnitUserId = outsideJson.RootElement.GetProperty("id").GetInt64();
                }

                using (var createOutsideTenantAsAdmin = await admin.PostAsJsonAsync("/api/v2/users", new
                       {
                           username = outOfTenantUsername,
                           role = managedRoleCode,
                           tenantCode = otherTenantCode,
                           tenantCodes = new[] { otherTenantCode },
                           operatingUnitIds = new[] { otherTenantUnitId },
                           fullName = "Out of tenant customer",
                           mobilePhone = outOfTenantPhone,
                           isActive = true
                       }))
                {
                    Assert.Equal(HttpStatusCode.Created, createOutsideTenantAsAdmin.StatusCode);
                    using var outsideJson = JsonDocument.Parse(await createOutsideTenantAsAdmin.Content.ReadAsStringAsync());
                    outOfTenantUserId = outsideJson.RootElement.GetProperty("id").GetInt64();
                }

                using (var userList = await manager.GetAsync("/api/v2/users"))
                {
                    Assert.Equal(HttpStatusCode.OK, userList.StatusCode);
                    using var usersJson = JsonDocument.Parse(await userList.Content.ReadAsStringAsync());
                    var usernames = usersJson.RootElement.GetProperty("items").EnumerateArray()
                        .Select(item => item.GetProperty("username").GetString()).ToArray();
                    Assert.True(usersJson.RootElement.GetProperty("total").GetInt32() >= usernames.Length);
                    Assert.Contains(inScopeUsername, usernames);
                    Assert.DoesNotContain(outOfUnitUsername, usernames);
                    Assert.DoesNotContain(outOfTenantUsername, usernames);
                }
                using (var summaryResponse = await manager.GetAsync(
                           $"/api/v2/users/summary?roles={roleCode}"))
                {
                    Assert.Equal(HttpStatusCode.OK, summaryResponse.StatusCode);
                    Assert.Equal("no-store", summaryResponse.Headers.CacheControl?.ToString());
                    using var summary = JsonDocument.Parse(await summaryResponse.Content.ReadAsStringAsync());
                    Assert.Equal(2, summary.RootElement.GetProperty("active").GetInt32());
                    Assert.Equal(0, summary.RootElement.GetProperty("inactive").GetInt32());
                    Assert.Equal(0, summary.RootElement.GetProperty("pendingReview").GetInt32());
                    Assert.Equal(0, summary.RootElement.GetProperty("archived").GetInt32());
                    Assert.Equal(2, summary.RootElement.GetProperty("total").GetInt32());
                    Assert.Equal(2, summary.RootElement.GetProperty("nonArchivedTotal").GetInt32());
                }
                using (var filteredUsers = await manager.GetAsync(
                           $"/api/v2/users?roles={managedRoleCode}&tenantCodes={tenantCode}" +
                           $"&operatingUnitIds={allowedUnitId}&sortBy=fullName&sortDirection=desc"))
                {
                    Assert.Equal(HttpStatusCode.OK, filteredUsers.StatusCode);
                    using var usersJson = JsonDocument.Parse(await filteredUsers.Content.ReadAsStringAsync());
                    Assert.Equal(1, usersJson.RootElement.GetProperty("total").GetInt32());
                    Assert.Equal(inScopeUsername,
                        usersJson.RootElement.GetProperty("items")[0].GetProperty("username").GetString());
                }
                using (var forbiddenUnitFilter = await manager.GetAsync(
                           $"/api/v2/users?operatingUnitIds={otherUnitId}"))
                    Assert.Equal(HttpStatusCode.Forbidden, forbiddenUnitFilter.StatusCode);
                using (var forbiddenTenantFilter = await manager.GetAsync(
                           $"/api/v2/users?tenantCodes={otherTenantCode}"))
                    Assert.Equal(HttpStatusCode.Forbidden, forbiddenTenantFilter.StatusCode);

                using (var outOfScopeUpdate = await manager.PutAsJsonAsync($"/api/v2/users/{outOfUnitUserId}", new
                       {
                           role = managedRoleCode,
                           tenantCode,
                           tenantCodes = new[] { tenantCode },
                           operatingUnitIds = new[] { allowedUnitId },
                           isActive = false
                       }))
                    Assert.Equal(HttpStatusCode.NotFound, outOfScopeUpdate.StatusCode);
                using (var outOfScopePasswordReset = await manager.PostAsJsonAsync(
                           $"/api/v2/users/{outOfTenantUserId}/password", new { password = "Reset-Outside-1!" }))
                    Assert.Equal(HttpStatusCode.NotFound, outOfScopePasswordReset.StatusCode);
                using (var outOfScopeArchive = await manager.DeleteAsync($"/api/v2/users/{outOfUnitUserId}"))
                    Assert.Equal(HttpStatusCode.NotFound, outOfScopeArchive.StatusCode);

                using (var updateInScope = await manager.PutAsJsonAsync($"/api/v2/users/{inScopeUserId}", new
                       {
                           role = managedRoleCode,
                           tenantCode,
                           tenantCodes = new[] { tenantCode },
                           operatingUnitIds = new[] { allowedUnitId },
                           isActive = false
                       }))
                    Assert.Equal(HttpStatusCode.OK, updateInScope.StatusCode);
                using (var resetInScope = await manager.PutAsJsonAsync(
                           $"/api/v2/users/{inScopeUserId}/password", new { password = "Scoped-Reset-Password-1!" }))
                    Assert.Equal(HttpStatusCode.NoContent, resetInScope.StatusCode);
                using (var archiveInScope = await manager.DeleteAsync($"/api/v2/users/{inScopeUserId}"))
                    Assert.Equal(HttpStatusCode.OK, archiveInScope.StatusCode);
                using (var archivedSummaryResponse = await manager.GetAsync("/api/v2/users/summary"))
                {
                    using var summary = JsonDocument.Parse(await archivedSummaryResponse.Content.ReadAsStringAsync());
                    Assert.Equal(1, summary.RootElement.GetProperty("active").GetInt32());
                    Assert.Equal(0, summary.RootElement.GetProperty("inactive").GetInt32());
                    Assert.Equal(1, summary.RootElement.GetProperty("archived").GetInt32());
                    Assert.Equal(2, summary.RootElement.GetProperty("total").GetInt32());
                    Assert.Equal(1, summary.RootElement.GetProperty("nonArchivedTotal").GetInt32());
                }
                using (var restoreInScope = await manager.PatchAsJsonAsync($"/api/v2/users/{inScopeUserId}", new { isArchived = false }))
                    Assert.Equal(HttpStatusCode.OK, restoreInScope.StatusCode);

                using (var pendingResponse = await admin.PostAsJsonAsync("/api/v2/auth/register", new
                       {
                           username = pendingUsername,
                           password = registrationPassword,
                           fullName = "Pending user in managed tenant",
                           mobilePhone = pendingPhone,
                           tenantCode
                       }))
                {
                    Assert.Equal(HttpStatusCode.Accepted, pendingResponse.StatusCode);
                    using var pendingJson = JsonDocument.Parse(await pendingResponse.Content.ReadAsStringAsync());
                    pendingUserId = pendingJson.RootElement.GetProperty("id").GetInt64();
                    Assert.Equal($"/api/v2/users/{pendingUserId}", pendingResponse.Headers.Location?.OriginalString);
                }
                using (var approvePending = await manager.PostAsJsonAsync(
                           $"/api/v2/users/{pendingUserId}/reviews", new
                           {
                               decision = "approve",
                               role = managedRoleCode,
                               operatingUnitIds = new[] { allowedUnitId }
                           }))
                    Assert.Equal(HttpStatusCode.OK, approvePending.StatusCode);

                using (var badPendingResponse = await admin.PostAsJsonAsync("/api/v2/auth/register", new
                       {
                           username = badApprovalUsername,
                           password = registrationPassword,
                           fullName = "Pending user outside managed region",
                           mobilePhone = badApprovalPhone,
                           tenantCode
                       }))
                {
                    Assert.Equal(HttpStatusCode.Accepted, badPendingResponse.StatusCode);
                    using var badPendingJson = JsonDocument.Parse(await badPendingResponse.Content.ReadAsStringAsync());
                    badApprovalUserId = badPendingJson.RootElement.GetProperty("id").GetInt64();
                }
                using (var approveOutsideUnit = await manager.PostAsJsonAsync(
                           $"/api/v2/users/{badApprovalUserId}/reviews", new
                           {
                               decision = "approve",
                               role = managedRoleCode,
                               operatingUnitIds = new[] { otherUnitId }
                           }))
                    Assert.Equal(HttpStatusCode.Forbidden, approveOutsideUnit.StatusCode);

                using (var pendingSummaryResponse = await manager.GetAsync("/api/v2/users/summary"))
                {
                    using var summary = JsonDocument.Parse(await pendingSummaryResponse.Content.ReadAsStringAsync());
                    Assert.Equal(2, summary.RootElement.GetProperty("active").GetInt32());
                    Assert.Equal(1, summary.RootElement.GetProperty("inactive").GetInt32());
                    Assert.Equal(1, summary.RootElement.GetProperty("pendingReview").GetInt32());
                    Assert.Equal(0, summary.RootElement.GetProperty("archived").GetInt32());
                    Assert.Equal(4, summary.RootElement.GetProperty("total").GetInt32());
                    Assert.Equal(4, summary.RootElement.GetProperty("nonArchivedTotal").GetInt32());
                }
            }
        }
        finally
        {
            await using var cleanupDb = new WaterMeterDbContext(dbOptions);
            var usernames = new[]
            {
                managerUsername, inScopeUsername, outOfUnitUsername, outOfTenantUsername,
                pendingUsername, badApprovalUsername, $"elevate-{suffix[..10]}"
            };
            var userIds = await cleanupDb.ApiUsers.Where(user => usernames.Contains(user.Username))
                .Select(user => user.Id).ToArrayAsync();
            await cleanupDb.ApiUserSessions.Where(session => userIds.Contains(session.UserId)).ExecuteDeleteAsync();
            await cleanupDb.ApiUserOperatingUnits.Where(assignment => userIds.Contains(assignment.ApiUserId)).ExecuteDeleteAsync();
            await cleanupDb.ApiUserTenants.Where(assignment => userIds.Contains(assignment.ApiUserId)).ExecuteDeleteAsync();
            await cleanupDb.ApiUsers.Where(user => userIds.Contains(user.Id)).ExecuteDeleteAsync();
            await cleanupDb.OperatingUnits.Where(unit => new[] { allowedUnitId, otherUnitId, otherTenantUnitId }
                .Contains(unit.Id)).ExecuteDeleteAsync();

            if (roleId > 0)
            {
                using var deleteRole = await admin.DeleteAsync($"/api/v2/roles/{roleId}");
                Assert.Equal(HttpStatusCode.NoContent, deleteRole.StatusCode);
            }
            if (managedRoleId > 0)
            {
                using var deleteRole = await admin.DeleteAsync($"/api/v2/roles/{managedRoleId}");
                Assert.Equal(HttpStatusCode.NoContent, deleteRole.StatusCode);
            }
            if (tenantId > 0 || otherTenantId > 0)
                await cleanupDb.Tenants.Where(tenant => tenant.Id == tenantId || tenant.Id == otherTenantId)
                    .ExecuteDeleteAsync();
        }
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} must be configured for E2E tests.");

    private static string MobilePhone() => $"09{Random.Shared.Next(100_000_000, 999_999_999)}";
}
