using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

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

            using var updateProtectedResponse = await client.PutAsJsonAsync(
                $"/api/v1/roles/{adminRole.GetProperty("id").GetInt64()}", new
                {
                    code = "renamed-admin",
                    name = adminRole.GetProperty("name").GetString(),
                    permissions = adminRole.GetProperty("permissions").EnumerateArray()
                        .Select(permission => permission.GetString()).ToArray()
                });
            Assert.Equal(HttpStatusCode.Conflict, updateProtectedResponse.StatusCode);

            using var deleteProtectedResponse = await client.DeleteAsync(
                $"/api/v1/roles/{adminRole.GetProperty("id").GetInt64()}");
            Assert.Equal(HttpStatusCode.Conflict, deleteProtectedResponse.StatusCode);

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

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} must be configured for E2E tests.");
}
