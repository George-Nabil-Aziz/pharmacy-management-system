using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class SessionTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static async Task<List<JsonElement>> ListAsync(TestUser actor, string url = "/api/v1/auth/sessions")
    {
        var response = await actor.GetAsync(url);
        response.Status.Should().Be(200);
        return [.. response.Body.EnumerateArray()];
    }

    private static async Task<Guid> CurrentIdAsync(TestUser user) => (await ListAsync(user)).Single(s => s.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid();

    [Fact] // US-01-16-AC1, TS-01-076
    public async Task Users_see_only_their_own_active_sessions()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.SignInAsync(user.Id, user.Email);
        await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("UPDATE identity.sessions SET user_agent = 'Mozilla/5.0 (Windows NT 10.0) Chrome/140.0 Safari/537.36' WHERE user_id = @u", ("u", user.Id));

        var sessions = await ListAsync(user);

        sessions.Should().HaveCount(2);
        sessions.Count(s => s.GetProperty("isCurrent").GetBoolean()).Should().Be(1);
        sessions[0].GetProperty("deviceLabel").GetString().Should().Be("Chrome on Windows");
        sessions[0].GetProperty("ipAddress").GetString().Should().StartWith("10.");
        sessions[0].TryGetProperty("createdAt", out _).Should().BeTrue();
        sessions[0].TryGetProperty("lastActivityAt", out _).Should().BeTrue();

        await pharmacy.ExecuteAsync("UPDATE identity.sessions SET last_activity_at = now() - interval '15 days' WHERE user_id = @u AND id <> @s", ("u", user.Id), ("s", await CurrentIdAsync(user)));
        (await ListAsync(user)).Should().ContainSingle("the other one can no longer be refreshed");
        (await pharmacy.AnonymousAsync("/api/v1/auth/logout-all")).Code.Should().Be("IDENTITY.UNAUTHENTICATED");
    }

    [Fact] // US-01-16-AC2, TS-01-077
    public async Task Users_end_their_own_sessions()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var second = await pharmacy.SignInAsync(user.Id, user.Email);
        var stranger = await pharmacy.UserAsync(SystemRoles.Cashier);
        var secondId = await CurrentIdAsync(second);

        (await user.DeleteAsync($"/api/v1/auth/sessions/{secondId}")).Status.Should().Be(204);
        (await second.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await user.DeleteAsync($"/api/v1/auth/sessions/{secondId}")).Status.Should().Be(204);
        (await pharmacy.AuditCountAsync("IDENTITY.SESSION_REVOKED", secondId)).Should().Be(1, "repeating it changes nothing");

        (await user.DeleteAsync($"/api/v1/auth/sessions/{await CurrentIdAsync(stranger)}")).Code.Should().Be("IDENTITY.SESSION_NOT_FOUND");
        (await stranger.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);

        (await user.DeleteAsync($"/api/v1/auth/sessions/{await CurrentIdAsync(user)}")).Status.Should().Be(204);
        (await user.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
    }

    [Fact] // US-01-16-AC3, TS-01-078, TS-01-079 (first part; the session limit is in AuthServiceTests)
    public async Task Administrators_manage_sessions_only_within_their_scope()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var second = await pharmacy.SignInAsync(user.Id, user.Email);
        var both = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.BranchId, pharmacy.OtherBranchId);
        var (url, secondId) = ($"/api/v1/users/{user.Id}/sessions", await CurrentIdAsync(second));

        (await ListAsync(manager, url)).Should().HaveCount(2).And.OnlyContain(s => !s.GetProperty("isCurrent").GetBoolean());
        (await both.GetAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await both.DeleteAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.GetAsync($"/api/v1/users/{both.Id}/sessions")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.DeleteAsync($"/api/v1/users/{both.Id}/sessions")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.DeleteAsync($"/api/v1/users/{both.Id}/sessions/{await CurrentIdAsync(both)}")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.DeleteAsync($"{url}/{await CurrentIdAsync(both)}")).Code.Should().Be("IDENTITY.SESSION_NOT_FOUND", "the session belongs to another user");
        (await both.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);

        (await manager.DeleteAsync($"{url}/{secondId}")).Status.Should().Be(204);
        (await second.GetAsync("/api/v1/auth/me")).Status.Should().Be(401);
        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);

        (await manager.DeleteAsync(url)).Status.Should().Be(204);
        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(401);
        (await ListAsync(manager, url)).Should().BeEmpty();
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = @u AND revoke_reason = 'AdminRevoked'", ("u", user.Id))).Should().Be(2);
        (await pharmacy.AuditCountAsync("IDENTITY.SESSION_REVOKED", user.Id)).Should().Be(1);
    }
}
