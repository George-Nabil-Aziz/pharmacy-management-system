using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class LockoutTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task LockAsync(TestUser user)
    {
        for (var i = 0; i < 5; i++) await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");
    }

    [Fact] // US-01-07-AC1, AC5, AC6, TS-01-031, TS-01-034
    public async Task A_lockout_is_audited_and_a_manager_ends_it_early()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await LockAsync(user);
        (await pharmacy.AuditCountAsync("IDENTITY.ACCOUNT_LOCKED", user.Id)).Should().Be(1);

        (await cashier.PostAsync($"/api/v1/users/{user.Id}/unlock")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(423);

        (await manager.PostAsync($"/api/v1/users/{user.Id}/unlock")).Status.Should().Be(204);
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(200);
        (await pharmacy.AuditCountAsync("IDENTITY.ACCOUNT_UNLOCKED", user.Id)).Should().Be(1);

        (await manager.PostAsync($"/api/v1/users/{user.Id}/unlock")).Code.Should().Be("IDENTITY.INVALID_STATUS_TRANSITION");
        (await manager.PostAsync($"/api/v1/users/{pharmacy.OwnerId}/unlock")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.PostAsync($"/api/v1/users/{Guid.NewGuid()}/unlock")).Code.Should().Be("IDENTITY.USER_NOT_FOUND");
    }

    [Fact] // US-01-07-AC7, TS-01-035
    public async Task Login_history_is_paged_newest_first_without_hashes()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.SignInAsync(user.Id, user.Email); // one successful login
        await pharmacy.ExecuteAsync("""
            INSERT INTO identity.login_attempts (id, user_id, email_hash, ip_address, outcome, occurred_at)
            SELECT gen_random_uuid(), @u, repeat('a', 64), '10.0.0.1', 'Failed', now() - interval '1 hour' - (g / 2) * interval '1 minute' FROM generate_series(1, 59) g
            """, ("u", user.Id));
        var url = $"/api/v1/users/{user.Id}/login-attempts";

        var first = await pharmacy.Owner.GetAsync($"{url}?limit=50");
        first.Status.Should().Be(200);
        var second = await pharmacy.Owner.GetAsync($"{url}?limit=50&cursor={first["nextCursor"].GetString()}");

        first["items"].GetArrayLength().Should().Be(50);
        first["items"][0].GetProperty("outcome").GetString().Should().Be("Succeeded");
        first.Text.Should().NotContain(new string('a', 64), "the hash of the e-mail is not shown");
        second["items"].GetArrayLength().Should().Be(10);
        second["nextCursor"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        first["items"].EnumerateArray().Concat(second["items"].EnumerateArray()).Select(i => i.GetProperty("id").GetGuid()).Should().OnlyHaveUniqueItems();

        (await pharmacy.Owner.GetAsync($"{url}?limit=101")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await pharmacy.Owner.GetAsync($"{url}?cursor=abc")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await user.GetAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await (await pharmacy.UserAsync(SystemRoles.Manager)).GetAsync($"/api/v1/users/{pharmacy.OwnerId}/login-attempts")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
    }
}
