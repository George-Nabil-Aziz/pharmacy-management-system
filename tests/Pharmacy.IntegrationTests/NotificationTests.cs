using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-08: notification store, recipients and the notification center.</summary>
public sealed class NotificationTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/notifications";

    private static readonly Dictionary<string, object?> LowStock = new() { ["medicineName"] = new { en = "Panadol 500mg", ar = "بنادول" }, ["sellableQty"] = 12, ["reorderMin"] = 20 };

    /// <summary>Publishes as another module does: inside its own transaction, which is rolled back when <paramref name="commit"/> is false.</summary>
    private Task<Result> RequestAsync(Guid? branch, string? dedupKey = null, bool commit = true, string type = NotificationType.LowStock, Dictionary<string, object?>? parameters = null, Guid? medicine = null)
        => pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await pharmacy.Factory.Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(
                new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, branch, type, parameters ?? LowStock, "Medicine", medicine ?? Guid.NewGuid(), dedupKey));
            return commit ? Result.Success() : Result.Failure(new Error("TEST", "Rolled back.", ErrorKind.Conflict));
        });

    private static List<JsonElement> Items(ApiResponse page) => [.. page["items"].EnumerateArray()];

    private static async Task<List<JsonElement>> ListAsync(TestUser user, string query = "") => Items(await user.GetAsync(Url + "?limit=100" + query));

    [Fact] // US-10-08-AC1: the default routing of each type is in code and only uses real roles and permissions
    public void Every_type_has_a_valid_route()
    {
        var types = typeof(NotificationType).GetFields().Select(f => (string)f.GetRawConstantValue()!);
        NotificationRoutes.All.Keys.Should().BeEquivalentTo(types);
        foreach (var route in NotificationRoutes.All.Values)
        {
            PermissionCatalog.OrganizationPermissions.Select(p => p.Code).Should().Contain([route.Permission, .. route.OtherPermissions]);
            route.Roles.Should().BeSubsetOf(SystemRoles.All.Select(r => r.Code));
            route.Roles.Where(r => !SystemRoles.PermissionsOf(r).Contains(route.Permission)).Should().BeEmpty($"nobody of this role could receive {route.Type}");
        }
    }

    [Fact] // US-10-08-AC2/AC3, TS-10-045, TS-10-046
    public async Task Only_active_users_of_the_branch_with_the_right_role_receive_it()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        var otherBranch = await pharmacy.UserAsync(SystemRoles.Manager, branches: pharmacy.OtherBranchId);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var deactivated = await pharmacy.UserAsync(SystemRoles.Inventory);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", deactivated.Id));
        var medicine = Guid.NewGuid();

        await RequestAsync(pharmacy.BranchId, medicine: medicine);

        var item = (await ListAsync(manager)).Single();
        item.GetProperty("type").GetString().Should().Be("LOW_STOCK");
        item.GetProperty("severity").GetString().Should().Be("Warning");
        item.GetProperty("status").GetString().Should().Be("Unread");
        item.GetProperty("titleKey").GetString().Should().Be("notifications:lowStock.title");
        item.GetProperty("parameters").GetProperty("medicineName").GetProperty("ar").GetString().Should().Be("بنادول");
        item.GetProperty("entity").GetProperty("id").GetGuid().Should().Be(medicine);
        (await ListAsync(keeper)).Should().ContainSingle();
        (await ListAsync(otherBranch)).Should().BeEmpty();
        (await ListAsync(cashier)).Should().BeEmpty();
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients WHERE user_id = @u", ("u", deactivated.Id))).Should().Be(0);
    }

    [Fact] // the notification belongs to the publisher's transaction (D-13)
    public async Task A_rolled_back_change_leaves_no_notification_and_does_not_use_up_the_dedup_key()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        var key = Guid.NewGuid().ToString();

        await RequestAsync(pharmacy.BranchId, key, commit: false);
        (await ListAsync(keeper)).Should().BeEmpty();

        await RequestAsync(pharmacy.BranchId, key);
        (await ListAsync(keeper)).Should().ContainSingle();
    }

    [Fact] // SPEC-10 §13 cases 1 and 2, BR-10-010
    public async Task A_dedup_key_gives_one_notification_in_24_hours_also_for_parallel_requests()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        var key = Guid.NewGuid().ToString();

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => RequestAsync(pharmacy.BranchId, key)));
        (await ListAsync(keeper)).Should().ContainSingle();

        await pharmacy.ExecuteAsync("UPDATE platform.notification_dedup SET last_created_at = now() - interval '23 hours 50 minutes' WHERE dedup_key = @k", ("k", key));
        await RequestAsync(pharmacy.BranchId, key);
        (await ListAsync(keeper)).Should().ContainSingle();

        await pharmacy.ExecuteAsync("UPDATE platform.notification_dedup SET last_created_at = now() - interval '24 hours 1 minute' WHERE dedup_key = @k", ("k", key));
        await RequestAsync(pharmacy.BranchId, key);
        (await ListAsync(keeper)).Should().HaveCount(2);
    }

    [Fact] // BR-10-010: the clock of the server was ahead when the last one was sent
    public async Task A_dedup_key_from_the_future_does_not_silence_a_notification()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        var key = Guid.NewGuid().ToString();
        await RequestAsync(pharmacy.BranchId, key);
        Task SentAsync(string time) => pharmacy.ExecuteAsync($"UPDATE platform.notification_dedup SET last_created_at = now() + interval '{time}' WHERE dedup_key = @k", ("k", key));

        await SentAsync("50 minutes");
        await RequestAsync(pharmacy.BranchId, key);
        (await ListAsync(keeper)).Should().ContainSingle("a small difference is another request at the same time, or a small correction of the clock");

        await SentAsync("90 days");
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RequestAsync(pharmacy.BranchId, key)));
        await RequestAsync(pharmacy.BranchId, key);
        (await ListAsync(keeper)).Should().HaveCount(2, "one more, and not one each time");
    }

    [Fact] // BR-10-009: the parameters of each type are fixed, so patient data cannot slip in
    public async Task Unknown_types_and_parameters_are_programming_errors()
    {
        var parameter = () => RequestAsync(pharmacy.BranchId, parameters: new() { ["patientName"] = "x" });
        var type = () => RequestAsync(pharmacy.BranchId, type: "NOPE");

        await parameter.Should().ThrowAsync<ArgumentException>();
        await type.Should().ThrowAsync<ArgumentException>();
    }

    [Fact] // US-10-08-AC4, US-10-13-AC1 (the screen is tested in notifications.test.tsx), TS-10-047
    public async Task The_list_has_pages_and_the_unread_count_is_split_by_branch()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Inventory, branches: [pharmacy.BranchId, pharmacy.OtherBranchId]);
        for (var i = 0; i < 9; i++)
        {
            await RequestAsync(i < 6 ? pharmacy.BranchId : pharmacy.OtherBranchId);
        }

        var all = (await ListAsync(user)).Select(i => i.GetProperty("id").GetGuid()).ToList(); // newest first
        await user.PostAsync($"{Url}/{all[0]}/dismiss");
        await user.PostAsync($"{Url}/{all[1]}/read");

        var first = await user.GetAsync(Url + "?limit=5");
        var second = await user.GetAsync($"{Url}?limit=5&cursor={first["nextCursor"].GetString()}");
        Items(first).Concat(Items(second)).Select(i => i.GetProperty("id").GetGuid()).Should().Equal(all.Skip(1));
        second["nextCursor"].ValueKind.Should().Be(JsonValueKind.Null);

        var count = await user.GetAsync(Url + "/unread-count");
        count["total"].GetInt32().Should().Be(7);
        count["byBranch"].GetProperty(pharmacy.BranchId.ToString()).GetInt32().Should().Be(6);
        count["byBranch"].GetProperty(pharmacy.OtherBranchId.ToString()).GetInt32().Should().Be(1);

        (await ListAsync(user, "&status=Dismissed")).Should().ContainSingle();
        (await ListAsync(user, $"&branchId={pharmacy.BranchId}")).Should().HaveCount(6);
        (await ListAsync(user, "&type=NEAR_EXPIRY")).Should().BeEmpty();
        (await user.GetAsync(Url + "?limit=500")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await user.GetAsync(Url + "?status=Gone")).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-10-13-AC2, US-10-08-AC5/AC6/AC7, TS-10-048, TS-10-049, TS-10-050
    public async Task Status_changes_are_repeatable_and_limited_to_the_own_notifications()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Inventory, branches: [pharmacy.BranchId, pharmacy.OtherBranchId]);
        var stranger = await pharmacy.UserAsync(SystemRoles.Cashier);
        await RequestAsync(pharmacy.BranchId);
        await RequestAsync(pharmacy.BranchId);
        await RequestAsync(pharmacy.OtherBranchId);
        var id = (await ListAsync(user))[2].GetProperty("id").GetGuid();
        Task<DateTime> ReadAtAsync() => pharmacy.ScalarAsync<DateTime>("SELECT read_at FROM platform.notification_recipients WHERE notification_id = @n AND user_id = @u", ("n", id), ("u", user.Id));

        (await stranger.PostAsync($"{Url}/{id}/read")).Code.Should().Be("NOTIFICATIONS.NOT_FOUND");
        (await stranger.PostAsync($"{Url}/{id}/dismiss")).Status.Should().Be(404);
        (await ListAsync(user, "&status=Unread")).Should().HaveCount(3);

        (await user.PostAsync($"{Url}/{id}/read")).Status.Should().Be(204);
        var readAt = await ReadAtAsync();
        (await user.PostAsync($"{Url}/{id}/read")).Status.Should().Be(204);
        (await ReadAtAsync()).Should().Be(readAt);

        (await user.PostAsync($"{Url}/{id}/dismiss")).Status.Should().Be(204);
        (await user.PostAsync($"{Url}/{id}/dismiss")).Status.Should().Be(204);
        var invalid = await user.PostAsync($"{Url}/{id}/read");
        invalid.Status.Should().Be(409);
        invalid.Code.Should().Be("NOTIFICATIONS.INVALID_STATUS_TRANSITION");

        (await user.PostAsync($"{Url}/read-all?branchId={pharmacy.BranchId}")).Status.Should().Be(204);
        (await ListAsync(user, "&status=Unread")).Single().GetProperty("branchId").GetGuid().Should().Be(pharmacy.OtherBranchId);
        (await ListAsync(user, "&status=Dismissed")).Should().ContainSingle("read-all does not touch dismissed notifications");
    }

    [Fact] // US-10-08-AC8, US-10-13-AC3, TS-10-051: every system role has the permission, so the user here has no role
    public async Task The_center_needs_the_permission()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", user.Id));

        (await user.GetAsync(Url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // US-10-08-AC9, TS-10-052
    public async Task The_purge_job_deletes_notifications_older_than_90_days()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        await RequestAsync(pharmacy.BranchId);
        await RequestAsync(pharmacy.BranchId);
        var ids = (await ListAsync(keeper)).Select(i => i.GetProperty("id").GetGuid()).ToList();
        await pharmacy.ExecuteAsync("UPDATE platform.notifications SET created_at = now() - interval '91 days' WHERE id = @i", ("i", ids[0]));
        await pharmacy.ExecuteAsync("UPDATE platform.notifications SET created_at = now() - interval '89 days' WHERE id = @i", ("i", ids[1]));

        await pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == "platform.notification-purge").RunAsync(CancellationToken.None);

        (await ListAsync(keeper)).Select(i => i.GetProperty("id").GetGuid()).Should().Equal(ids[1]);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients WHERE notification_id = @i", ("i", ids[0]))).Should().Be(0);
    }
}
