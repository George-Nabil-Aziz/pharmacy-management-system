using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Host.Bootstrap;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A provisioned pharmacy with a running API and helpers to create users with a role and call endpoints as them.
/// A second branch exists only so that the cross-branch checks (CS-07) can be exercised.
/// </summary>
public sealed class TestPharmacy : IAsyncLifetime
{
    public const string Password = "Nile-Pharma-2026";
    private readonly PostgreSqlFixture _db = new();

    public ApiFactory Factory { get; private set; } = null!;

    public string ConnectionString => _db.ConnectionString;

    public Guid OrganizationId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid OtherBranchId { get; } = Guid.CreateVersion7();

    public Guid OwnerId { get; private set; }

    public TestUser Owner { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        var provisioned = (await new OrganizationProvisioner(ConnectionString, TimeProvider.System).ProvisionAsync(new ProvisioningDefinition(
            new OrganizationDefinition("صيدلية النور", null),
            new BranchDefinition("CAI01", "الفرع الرئيسي", "Africa/Cairo"),
            new OwnerDefinition("owner@example.eg", "Omar Owner", Password)), false)).Value!;
        (OrganizationId, BranchId, OwnerId) = (provisioned.OrganizationId, provisioned.BranchId, provisioned.OwnerUserId);
        await ExecuteAsync("UPDATE identity.users SET must_change_password = false");
        await ExecuteAsync("INSERT INTO org.branches (id, organization_id, code, name) VALUES (@id, @org, 'ALX02', 'فرع الإسكندرية')", ("id", OtherBranchId), ("org", OrganizationId));
        Factory = new ApiFactory(_db);
        Owner = await SignInAsync(OwnerId, "owner@example.eg");
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _db.DisposeAsync();
    }

    /// <summary>Sends the headers that the web application sends.</summary>
    public HttpClient Client()
    {
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        client.Timeout = TimeSpan.FromMinutes(5); // the tests have their own limits, and the largest import may take 3 minutes
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        client.DefaultRequestHeaders.Add("Origin", "http://localhost");
        return client;
    }

    /// <summary>Creates an active user with one system role, assigned to the main branch (or the given ones), and signs in.</summary>
    public async Task<TestUser> UserAsync(string role, bool allBranches = false, params Guid[] branches)
    {
        var email = $"{role.ToLowerInvariant()}{Guid.NewGuid():N}@example.eg";
        // Copies the Owner's password hash and opens the session directly: hashing passwords is slow on purpose, and the
        // real sign-in has its own tests.
        var id = Guid.CreateVersion7();
        await ExecuteAsync("""
            INSERT INTO identity.users (id, organization_id, email, full_name, password_hash, status, must_change_password, security_stamp, created_at, updated_at)
            SELECT @u, organization_id, @e, @n, password_hash, 'Active', false, gen_random_uuid(), now(), now() FROM identity.users WHERE id = @owner
            """, ("u", id), ("e", email), ("n", $"Test {role}"), ("owner", OwnerId));
        await ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT @o, @u, id FROM identity.roles WHERE organization_id = @o AND system_code = @r",
            ("u", id), ("o", OrganizationId), ("r", role));
        await ExecuteAsync("UPDATE identity.users SET all_branches = @all WHERE id = @u", ("u", id), ("all", allBranches));
        var assigned = allBranches ? [] : branches.Length == 0 ? [BranchId] : branches;
        for (var i = 0; i < assigned.Length; i++)
        {
            await ExecuteAsync("INSERT INTO identity.user_branches (organization_id, user_id, branch_id, is_default) VALUES (@o, @u, @b, @d)", ("o", OrganizationId), ("u", id), ("b", assigned[i]), ("d", i == 0));
        }

        var session = Guid.CreateVersion7();
        await ExecuteAsync("INSERT INTO identity.sessions (id, organization_id, user_id, created_at, last_activity_at) VALUES (@s, @o, @u, now(), now())",
            ("s", session), ("o", OrganizationId), ("u", id));
        return new TestUser(this, id, email, Factory.Services.GetRequiredService<TokenService>().CreateAccessToken(id, OrganizationId, session));
    }

    public async Task<TestUser> SignInAsync(Guid id, string email, string password = Password)
    {
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new { email, password }) };
        request.Headers.Add("X-Test-Remote-Ip", $"10.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}");
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new TestUser(this, id, email, body.GetProperty("accessToken").GetString()!);
    }

    /// <summary>Calls an anonymous endpoint, from a random IP address so that tests do not share rate limits.</summary>
    public async Task<ApiResponse> AnonymousAsync(string url, object? body = null, string? ip = null)
    {
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-Test-Remote-Ip", ip ?? $"10.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}");
        using var response = await client.SendAsync(request);
        return await TestUser.ReadAsync(response);
    }

    public Task<ApiResponse> LoginAsync(string email, string password = Password) => AnonymousAsync("/api/v1/auth/login", new { email, password });

    public Task<Guid> RoleIdAsync(string systemCode) => ScalarAsync<Guid>("SELECT id FROM identity.roles WHERE system_code = @c", ("c", systemCode));

    /// <summary>Text of the newest e-mail queued for this address.</summary>
    public Task<string> LastEmailAsync(string recipient) => ScalarAsync<string>("SELECT body FROM platform.emails WHERE recipient = @r ORDER BY id DESC LIMIT 1", ("r", recipient));

    /// <summary>The token of the link in the newest e-mail to this address.</summary>
    public async Task<string> LastTokenAsync(string recipient) => (await LastEmailAsync(recipient)).Split("token=")[1].Split('\n')[0].Trim();

    public async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public Task<long> AuditCountAsync(string action, Guid entityId)
        => ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = @a AND entity_id = @e", ("a", action), ("e", entityId));

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, (string Name, object Value)[] parameters)
    {
#pragma warning disable CA2100 // Test SQL is constant.
        var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}

public sealed record ApiResponse(int Status, JsonElement Body, string? ETag, string Text)
{
    public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("code", out var code) ? code.GetString() : null;

    public JsonElement this[string property] => Body.GetProperty(property);

    public Guid Id => Body.GetProperty("id").GetGuid();
}

/// <summary>A signed-in user of the test pharmacy.</summary>
public sealed record TestUser(TestPharmacy Pharmacy, Guid Id, string Email, string Token)
{
    public Task<ApiResponse> GetAsync(string url) => SendAsync(HttpMethod.Get, url);

    public Task<ApiResponse> PostAsync(string url, object? body = null, string? ifMatch = null, string? key = null) => SendAsync(HttpMethod.Post, url, body, ifMatch, key);

    public Task<ApiResponse> PutAsync(string url, object? body = null, string? ifMatch = null) => SendAsync(HttpMethod.Put, url, body, ifMatch);

    public Task<ApiResponse> PatchAsync(string url, object? body = null, string? ifMatch = null) => SendAsync(HttpMethod.Patch, url, body, ifMatch);

    public Task<ApiResponse> DeleteAsync(string url, string? ifMatch = null) => SendAsync(HttpMethod.Delete, url, null, ifMatch);

    public async Task<ApiResponse> SendAsync(HttpMethod method, string url, object? body = null, string? ifMatch = null, string? key = null)
    {
        using var client = Pharmacy.Client();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : body as HttpContent ?? JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", Token);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request);
        return await ReadAsync(response);
    }

    public static async Task<ApiResponse> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        var isJson = response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.Ordinal) == true && text.Length > 0;
        return new ApiResponse((int)response.StatusCode, isJson ? JsonSerializer.Deserialize<JsonElement>(text) : default, response.Headers.ETag?.ToString(), text);
    }
}
