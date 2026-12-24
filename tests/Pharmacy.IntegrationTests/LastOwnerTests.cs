using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>BR-01-007. In its own class because the tests leave a single owner behind.</summary>
public sealed class LastOwnerTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task<(TestUser A, TestUser B)> OnlyTwoOwnersAsync()
    {
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated'");
        return (await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true), await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true));
    }

    /// <summary>Starts both requests while the owner lock is taken and releases it when both wait, so they really overlap.</summary>
    private async Task<ApiResponse[]> OverlapAsync(Func<Task<ApiResponse>> first, Func<Task<ApiResponse>> second)
    {
        await using var connection = new NpgsqlConnection(pharmacy.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM identity.roles WHERE system_code = 'OWNER' FOR UPDATE", connection, tx))
        {
            await hold.ExecuteNonQueryAsync();
        }

        var requests = new[] { Task.Run(first), Task.Run(second) };
        for (var i = 0; i < 100 && await WaitingAsync() < 2; i++) await Task.Delay(20);
        (await WaitingAsync()).Should().Be(2, "both changes must wait for the same lock");
        await tx.CommitAsync();
        return await Task.WhenAll(requests);
    }

    private Task<long> WaitingAsync() => pharmacy.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");

    private Task<long> ActiveOwnersAsync() => pharmacy.ScalarAsync<long>("""
        SELECT count(*) FROM identity.users u JOIN identity.user_roles ur ON ur.user_id = u.id JOIN identity.roles r ON r.id = ur.role_id
        WHERE r.system_code = 'OWNER' AND u.status = 'Active'
        """);

    [Fact] // US-01-15-AC3, SPEC-01 §18
    public async Task Two_owners_who_deactivate_each_other_at_the_same_time_leave_one()
    {
        var (a, b) = await OnlyTwoOwnersAsync();

        var responses = await OverlapAsync(
            () => a.PostAsync($"/api/v1/users/{b.Id}/deactivate", new { reason = "Race" }),
            () => b.PostAsync($"/api/v1/users/{a.Id}/deactivate", new { reason = "Race" }));

        responses.Select(r => r.Status).Should().BeEquivalentTo([204, 409]);
        responses.Single(r => r.Status == 409).Code.Should().Be("IDENTITY.LAST_OWNER");
        (await ActiveOwnersAsync()).Should().Be(1);
    }

    [Fact] // US-01-14-AC3
    public async Task Two_owners_who_demote_each_other_at_the_same_time_leave_one()
    {
        var (a, b) = await OnlyTwoOwnersAsync();
        var body = new { roleIds = new[] { await pharmacy.RoleIdAsync(SystemRoles.Cashier) } };
        var (etagA, etagB) = ((await b.GetAsync($"/api/v1/users/{a.Id}")).ETag, (await a.GetAsync($"/api/v1/users/{b.Id}")).ETag);

        var responses = await OverlapAsync(
            () => a.PutAsync($"/api/v1/users/{b.Id}/roles", body, etagB),
            () => b.PutAsync($"/api/v1/users/{a.Id}/roles", body, etagA));

        responses.Select(r => r.Status).Should().BeEquivalentTo([200, 409]);
        responses.Single(r => r.Status == 409).Code.Should().Be("IDENTITY.LAST_OWNER");
        (await ActiveOwnersAsync()).Should().Be(1);
    }
}
