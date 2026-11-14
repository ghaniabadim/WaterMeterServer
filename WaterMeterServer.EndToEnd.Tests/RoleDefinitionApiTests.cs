using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class RoleDefinitionApiTests
{
    [Fact]
    public async Task Role_catalog_can_list_create_update_and_delete_unprotected_roles()
    {
        var baseUrl = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        client.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);

        using var roleListResponse = await client.GetAsync("/api/v1/roles");
        Assert.Equal(HttpStatusCode.OK, roleListResponse.StatusCode);
        using var roleListJson = JsonDocument.Parse(await roleListResponse.Content.ReadAsStringAsync());
        var roleItems = roleListJson.RootElement.EnumerateArray().ToArray();
        Assert.Equal(
            ["admin", "support", "technician", "manager-l1", "manager-l2", "customer"],
            roleItems.Select(item => item.GetProperty("code").GetString()!).ToArray());
        var adminRole = Assert.Single(roleItems, item => item.GetProperty("code").GetString() == "admin");
        Assert.True(adminRole.GetProperty("isProtected").GetBoolean());

        using var permissionListResponse = await client.GetAsync("/api/v1/permissions");
        Assert.Equal(HttpStatusCode.OK, permissionListResponse.StatusCode);
        using var permissionListJson = JsonDocument.Parse(await permissionListResponse.Content.ReadAsStringAsync());
        Assert.Contains(permissionListJson.RootElement.EnumerateArray(),
            item => item.GetProperty("code").GetString() == "data.read");

        foreach (var editableRole in roleItems.Where(item => !item.GetProperty("isProtected").GetBoolean()))
        {
            long editableRoleId = editableRole.GetProperty("id").GetInt64();
            string editableRoleCode = editableRole.GetProperty("code").GetString()!;
            string editableRoleName = editableRole.GetProperty("name").GetString()!;
            string[] editableRolePermissions = editableRole.GetProperty("permissions").EnumerateArray()
                .Select(permission => permission.GetString()!).ToArray();
            try
            {
                using var editResponse = await client.PutAsJsonAsync($"/api/v1/roles/{editableRoleId}", new
                {
                    code = editableRoleCode,
                    name = $"{editableRoleName} E2E",
                    permissions = editableRolePermissions.Append("audit.read").Distinct().ToArray()
                });
                Assert.Equal(HttpStatusCode.OK, editResponse.StatusCode);
                using var editJson = JsonDocument.Parse(await editResponse.Content.ReadAsStringAsync());
                Assert.Equal($"{editableRoleName} E2E", editJson.RootElement.GetProperty("name").GetString());
                Assert.Contains(editJson.RootElement.GetProperty("permissions").EnumerateArray(),
                    permission => permission.GetString() == "audit.read");
            }
            finally
            {
                using var restoreResponse = await client.PutAsJsonAsync($"/api/v1/roles/{editableRoleId}", new
                {
                    code = editableRoleCode,
                    name = editableRoleName,
                    permissions = editableRolePermissions
                });
                Assert.Equal(HttpStatusCode.OK, restoreResponse.StatusCode);
            }
        }

        string code = $"e2e-{Guid.NewGuid():N}";
        long createdRoleId = 0;
        try
        {
            using var createResponse = await client.PostAsJsonAsync("/api/v1/roles", new
            {
                code,
                name = "E2E role before update",
                permissions = new[] { "data.read" }
            });
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            using var createJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
            createdRoleId = createJson.RootElement.GetProperty("id").GetInt64();
            Assert.Equal(code, createJson.RootElement.GetProperty("code").GetString());

            using var duplicateResponse = await client.PostAsJsonAsync("/api/v1/roles", new
            {
                code,
                name = "Duplicate role",
                permissions = new[] { "data.read" }
            });
            Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);

            string protectedCode = adminRole.GetProperty("code").GetString()!;
            string protectedName = adminRole.GetProperty("name").GetString()!;
            string[] protectedPermissions = adminRole.GetProperty("permissions").EnumerateArray()
                .Select(permission => permission.GetString()!).ToArray();
            long protectedRoleId = adminRole.GetProperty("id").GetInt64();
            using var updateProtectedCodeResponse = await client.PutAsJsonAsync(
                $"/api/v1/roles/{protectedRoleId}", new
                {
                    code = "renamed-admin",
                    name = protectedName,
                    permissions = protectedPermissions
                });
            Assert.Equal(HttpStatusCode.Conflict, updateProtectedCodeResponse.StatusCode);

            using var updateProtectedPermissionsResponse = await client.PutAsJsonAsync(
                $"/api/v1/roles/{protectedRoleId}", new
                {
                    code = protectedCode,
                    name = protectedName,
                    permissions = new[] { "data.read", "users.manage", "roles.manage" }
                });
            Assert.Equal(HttpStatusCode.Conflict, updateProtectedPermissionsResponse.StatusCode);

            using var deleteProtectedResponse = await client.DeleteAsync($"/api/v1/roles/{protectedRoleId}");
            Assert.Equal(HttpStatusCode.Conflict, deleteProtectedResponse.StatusCode);

            try
            {
                using var editProtectedResponse = await client.PutAsJsonAsync(
                    $"/api/v1/roles/{protectedRoleId}", new
                    {
                        code = protectedCode,
                        name = "E2E editable protected role",
                        permissions = protectedPermissions
                    });
                Assert.Equal(HttpStatusCode.OK, editProtectedResponse.StatusCode);
                using var editProtectedJson = JsonDocument.Parse(await editProtectedResponse.Content.ReadAsStringAsync());
                Assert.Equal("E2E editable protected role", editProtectedJson.RootElement.GetProperty("name").GetString());
                Assert.Equal(protectedPermissions.Order(), editProtectedJson.RootElement
                    .GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()).Order());
            }
            finally
            {
                using var restoreProtectedResponse = await client.PutAsJsonAsync(
                    $"/api/v1/roles/{protectedRoleId}", new
                    {
                        code = protectedCode,
                        name = protectedName,
                        permissions = protectedPermissions
                    });
                Assert.Equal(HttpStatusCode.OK, restoreProtectedResponse.StatusCode);
            }

            using var updateResponse = await client.PutAsJsonAsync($"/api/v1/roles/{createdRoleId}", new
            {
                code,
                name = "E2E role after update",
                permissions = new[] { "data.read", "meters.manage" }
            });
            Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
            using var updateJson = JsonDocument.Parse(await updateResponse.Content.ReadAsStringAsync());
            Assert.Equal("E2E role after update", updateJson.RootElement.GetProperty("name").GetString());
            Assert.Contains(updateJson.RootElement.GetProperty("permissions").EnumerateArray(),
                permission => permission.GetString() == "meters.manage");

            using var deleteResponse = await client.DeleteAsync($"/api/v1/roles/{createdRoleId}");
            Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
            createdRoleId = 0;
        }
        finally
        {
            if (createdRoleId > 0)
                using (await client.DeleteAsync($"/api/v1/roles/{createdRoleId}")) { }
        }
    }

    [Fact]
    public async Task Permission_changes_apply_to_an_existing_user_session_on_the_next_request()
    {
        var baseUrl = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        string suffix = Guid.NewGuid().ToString("N");
        string roleCode = $"live-{suffix[..12]}";
        string username = $"roleuser-{suffix[..8]}";
        string tenantCode = $"role-tenant-{suffix[..12]}";
        string mobilePhone = $"09{Random.Shared.Next(100_000_000, 999_999_999)}";
        const string replacementPassword = "Role-Refresh-Password-1!";
        long roleId = 0;
        long userId = 0;
        long tenantId = 0;
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(connection.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(connection.Host == "127.0.0.1" ? 55432 : 5432, connection.Port);
        Assert.Equal("mdm_test", connection.Database);
        Assert.Equal("mdm_test", connection.Username);
        Assert.Equal("mdm_test_only_password", connection.Password);
        var dbOptions = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, options => options.UseNodaTime()).Options;

        await using (var db = new WaterMeterDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "Role permission refresh test tenant",
                Code = tenantCode,
                Status = TenantStatus.Active,
                TimeZone = "UTC",
                CreatedAt = DateTime.UtcNow
            };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
        }

        using var admin = new HttpClient { BaseAddress = new Uri(baseUrl) };
        admin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
        try
        {
            using var createRole = await admin.PostAsJsonAsync("/api/v1/roles", new
            {
                code = roleCode,
                name = "Role permission refresh E2E",
                permissions = new[] { "data.read" }
            });
            Assert.Equal(HttpStatusCode.Created, createRole.StatusCode);
            using (var body = JsonDocument.Parse(await createRole.Content.ReadAsStringAsync()))
                roleId = body.RootElement.GetProperty("id").GetInt64();

            using var createUser = await admin.PostAsJsonAsync("/api/v1/users", new
            {
                username,
                role = roleCode,
                tenantCode,
                tenantCodes = new[] { tenantCode },
                fullName = "Role permission refresh test",
                mobilePhone,
                isActive = true
            });
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
            string initialPassword;
            using (var body = JsonDocument.Parse(await createUser.Content.ReadAsStringAsync()))
            {
                userId = body.RootElement.GetProperty("id").GetInt64();
                initialPassword = body.RootElement.GetProperty("initialPassword").GetString()!;
                Assert.NotEqual(mobilePhone, initialPassword);
                Assert.InRange(initialPassword.Length, 8, 256);
                Assert.Contains(initialPassword, char.IsLower);
                Assert.Contains(initialPassword, char.IsUpper);
                Assert.Contains(initialPassword, char.IsDigit);
                Assert.Contains(initialPassword, character => char.IsPunctuation(character) || char.IsSymbol(character));
                using var usersResponse = await admin.GetAsync($"/api/v1/users?search={Uri.EscapeDataString(username)}");
                Assert.Equal(HttpStatusCode.OK, usersResponse.StatusCode);
                using var usersJson = JsonDocument.Parse(await usersResponse.Content.ReadAsStringAsync());
                var listedUser = Assert.Single(usersJson.RootElement.EnumerateArray());
                Assert.False(listedUser.TryGetProperty("initialPassword", out var listedPassword) &&
                    listedPassword.GetString() == initialPassword);
                using var login = await admin.PostAsJsonAsync("/api/v1/auth/login",
                    new { username, password = mobilePhone });
                Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
                using var successfulLogin = await admin.PostAsJsonAsync("/api/v1/auth/login",
                    new { username, password = initialPassword });
                Assert.Equal(HttpStatusCode.OK, successfulLogin.StatusCode);
            }

            using var user = new HttpClient { BaseAddress = new Uri(baseUrl) };
            using (var login = await user.PostAsJsonAsync("/api/v1/auth/login",
                       new { username, password = initialPassword }))
            {
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
                Assert.True(body.RootElement.GetProperty("mustChangePassword").GetBoolean());
                user.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer", body.RootElement.GetProperty("accessToken").GetString());
            }

            using (var passwordChange = await user.PostAsJsonAsync("/api/v1/auth/password",
                       new { newPassword = replacementPassword }))
                Assert.Equal(HttpStatusCode.NoContent, passwordChange.StatusCode);
            using (var currentUserResponse = await user.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, currentUserResponse.StatusCode);
                using var currentUser = JsonDocument.Parse(await currentUserResponse.Content.ReadAsStringAsync());
                Assert.Contains(currentUser.RootElement.GetProperty("permissions").EnumerateArray(),
                    permission => permission.GetString() == "data.read");
            }
            using (var initiallyAllowed = await user.GetAsync("/api/v1/meters"))
                Assert.Equal(HttpStatusCode.OK, initiallyAllowed.StatusCode);

            using (var updateRole = await admin.PutAsJsonAsync($"/api/v1/roles/{roleId}", new
                       { code = roleCode, name = "Role permission refresh E2E", permissions = Array.Empty<string>() }))
                Assert.Equal(HttpStatusCode.OK, updateRole.StatusCode);
            using (var deniedAfterUpdate = await user.GetAsync("/api/v1/meters"))
                Assert.Equal(HttpStatusCode.Forbidden, deniedAfterUpdate.StatusCode);
            using (var currentUserResponse = await user.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, currentUserResponse.StatusCode);
                using var currentUser = JsonDocument.Parse(await currentUserResponse.Content.ReadAsStringAsync());
                Assert.Empty(currentUser.RootElement.GetProperty("permissions").EnumerateArray());
            }
        }
        finally
        {
            if (userId > 0)
            {
                using var deactivateUser = await admin.PutAsJsonAsync($"/api/v1/users/{userId}", new
                {
                    role = "customer",
                    tenantCode,
                    tenantCodes = new[] { tenantCode },
                    operatingUnitIds = Array.Empty<long>(),
                    isActive = false
                });
                Assert.Equal(HttpStatusCode.OK, deactivateUser.StatusCode);

                await using var cleanupDb = new WaterMeterDbContext(dbOptions);
                await cleanupDb.ApiUserSessions.Where(item => item.UserId == userId).ExecuteDeleteAsync();
                await cleanupDb.ApiUserOperatingUnits.Where(item => item.ApiUserId == userId).ExecuteDeleteAsync();
                await cleanupDb.ApiUserTenants.Where(item => item.ApiUserId == userId).ExecuteDeleteAsync();
                await cleanupDb.ApiUsers.Where(item => item.Id == userId).ExecuteDeleteAsync();
            }
            if (roleId > 0)
            {
                using var deleteRole = await admin.DeleteAsync($"/api/v1/roles/{roleId}");
                Assert.Equal(HttpStatusCode.NoContent, deleteRole.StatusCode);
            }
            if (tenantId > 0)
            {
                await using var cleanupDb = new WaterMeterDbContext(dbOptions);
                await cleanupDb.Tenants.Where(item => item.Id == tenantId).ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task Tenant_user_with_roles_manage_permission_cannot_manage_global_role_catalog()
    {
        var baseUrl = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        string suffix = Guid.NewGuid().ToString("N");
        string roleCode = $"role-manager-{suffix[..10]}";
        string username = $"roleuser-{suffix[..8]}";
        string tenantCode = $"role-tenant-{suffix[..12]}";
        string mobilePhone = $"09{Random.Shared.Next(100_000_000, 999_999_999)}";
        const string replacementPassword = "Role-Manager-Password-1!";
        long roleId = 0;
        long userId = 0;
        long tenantId = 0;
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var dbOptions = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, options => options.UseNodaTime()).Options;

        await using (var db = new WaterMeterDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            var tenant = new Tenant
            {
                Name = "Role manager scope test tenant",
                Code = tenantCode,
                Status = TenantStatus.Active,
                TimeZone = "UTC",
                CreatedAt = DateTime.UtcNow
            };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
        }

        using var admin = new HttpClient { BaseAddress = new Uri(baseUrl) };
        admin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
        try
        {
            using var createRole = await admin.PostAsJsonAsync("/api/v1/roles", new
            {
                code = roleCode,
                name = "Tenant role manager",
                permissions = new[] { "data.read", "roles.manage" }
            });
            Assert.Equal(HttpStatusCode.Created, createRole.StatusCode);
            using (var body = JsonDocument.Parse(await createRole.Content.ReadAsStringAsync()))
                roleId = body.RootElement.GetProperty("id").GetInt64();

            using var createUser = await admin.PostAsJsonAsync("/api/v1/users", new
            {
                username,
                role = roleCode,
                tenantCode,
                tenantCodes = new[] { tenantCode },
                fullName = "Tenant role manager E2E",
                mobilePhone,
                isActive = true
            });
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
            string initialPassword;
            using (var body = JsonDocument.Parse(await createUser.Content.ReadAsStringAsync()))
            {
                userId = body.RootElement.GetProperty("id").GetInt64();
                initialPassword = body.RootElement.GetProperty("initialPassword").GetString()!;
                Assert.NotEqual(mobilePhone, initialPassword);
            }

            using var user = new HttpClient { BaseAddress = new Uri(baseUrl) };
            using (var login = await user.PostAsJsonAsync("/api/v1/auth/login", new { username, password = initialPassword }))
            {
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
                user.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer", body.RootElement.GetProperty("accessToken").GetString());
            }

            using (var passwordChange = await user.PostAsJsonAsync("/api/v1/auth/password",
                       new { newPassword = replacementPassword }))
                Assert.Equal(HttpStatusCode.NoContent, passwordChange.StatusCode);
            using (var currentUserResponse = await user.GetAsync("/api/v1/auth/me"))
            {
                Assert.Equal(HttpStatusCode.OK, currentUserResponse.StatusCode);
                using var body = JsonDocument.Parse(await currentUserResponse.Content.ReadAsStringAsync());
                Assert.Contains(body.RootElement.GetProperty("permissions").EnumerateArray(),
                    permission => permission.GetString() == "roles.manage");
            }

            using (var roles = await user.GetAsync("/api/v1/roles"))
                Assert.Equal(HttpStatusCode.Forbidden, roles.StatusCode);
            using (var permissions = await user.GetAsync("/api/v1/permissions"))
                Assert.Equal(HttpStatusCode.Forbidden, permissions.StatusCode);
            using (var createRoleAsTenantUser = await user.PostAsJsonAsync("/api/v1/roles", new
                       { code = $"blocked-{suffix[..10]}", name = "Must not be created", permissions = new[] { "data.read" } }))
                Assert.Equal(HttpStatusCode.Forbidden, createRoleAsTenantUser.StatusCode);
            using (var users = await user.GetAsync("/api/v1/users"))
                Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);
            using (var createUserAsTenantUser = await user.PostAsJsonAsync("/api/v1/users", new
                       {
                           username = $"blocked-{suffix[..10]}", role = "customer", tenantCode,
                           fullName = "Must not be created", mobilePhone, isActive = true
                       }))
                Assert.Equal(HttpStatusCode.Forbidden, createUserAsTenantUser.StatusCode);
        }
        finally
        {
            if (userId > 0)
            {
                await using var cleanupDb = new WaterMeterDbContext(dbOptions);
                await cleanupDb.ApiUserSessions.Where(item => item.UserId == userId).ExecuteDeleteAsync();
                await cleanupDb.ApiUserOperatingUnits.Where(item => item.ApiUserId == userId).ExecuteDeleteAsync();
                await cleanupDb.ApiUserTenants.Where(item => item.ApiUserId == userId).ExecuteDeleteAsync();
                await cleanupDb.ApiUsers.Where(item => item.Id == userId).ExecuteDeleteAsync();
            }
            if (roleId > 0)
            {
                using var deleteRole = await admin.DeleteAsync($"/api/v1/roles/{roleId}");
                Assert.Equal(HttpStatusCode.NoContent, deleteRole.StatusCode);
            }
            if (tenantId > 0)
            {
                await using var cleanupDb = new WaterMeterDbContext(dbOptions);
                await cleanupDb.Tenants.Where(item => item.Id == tenantId).ExecuteDeleteAsync();
            }
        }
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} must be configured for E2E tests.");
}
