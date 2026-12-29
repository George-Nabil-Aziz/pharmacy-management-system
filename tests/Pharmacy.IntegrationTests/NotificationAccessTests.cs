using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;
using static Pharmacy.IntegrationTests.ReportData;

namespace Pharmacy.IntegrationTests;

/// <summary>R-6: whoever loses a role or a branch no longer sees what they could not receive today.</summary>
public sealed class NotificationAccessTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/notifications";

    private async Task<Guid> TellAsync(string type, Guid? branch, string? permission = null, Guid? recipient = null)
    {
        var entity = Guid.NewGuid();
        await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await pharmacy.Factory.Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(
                new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, branch, type, new Dictionary<string, object?>(), "Test", entity, Permission: permission, RecipientUserId: recipient));
            return Result.Success();
        });
        return await pharmacy.ScalarAsync<Guid>("SELECT id FROM platform.notifications WHERE entity_id = @e", ("e", entity));
    }

    private static async Task<List<string>> TypesAsync(TestUser user) => [.. (await user.GetAsync(Url)).Items().Select(i => i.GetProperty("type").GetString()!)];

    private static async Task<long> UnreadAsync(TestUser user) => (await user.GetAsync(Url + "/unread-count"))["total"].GetInt64();

    private async Task RoleAsync(TestUser user, string role)
    {
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", user.Id));
        await pharmacy.ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT @o, @u, id FROM identity.roles WHERE organization_id = @o AND system_code = @r", ("o", pharmacy.OrganizationId), ("u", user.Id), ("r", role));
    }

    [Fact] // R-6, BR-10-008
    public async Task A_lost_role_hides_its_notifications_until_it_is_back()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Manager);
        var (stock, cash) = (await TellAsync("LOW_STOCK", pharmacy.BranchId), await TellAsync("CASH_VARIANCE_ABOVE_THRESHOLD", pharmacy.BranchId));
        await TellAsync("EXPORT_READY", null, recipient: user.Id);
        (await UnreadAsync(user)).Should().Be(3);

        await RoleAsync(user, SystemRoles.Pharmacist); // may read the stock, not the cash of others

        (await TypesAsync(user)).Should().Equal("EXPORT_READY", "LOW_STOCK");
        (await UnreadAsync(user)).Should().Be(2);
        (await pharmacy.Factory.Services.GetRequiredService<NotificationReader>().CountUnreadAsync(pharmacy.OrganizationId, user.Id, CancellationToken.None)).Total.Should().Be(2, "open pages are told the same number");
        foreach (var action in new[] { "read", "dismiss" })
        {
            (await user.PostAsync($"{Url}/{cash}/{action}")).Code.Should().Be("NOTIFICATIONS.NOT_FOUND");
        }

        (await user.PostAsync($"{Url}/{stock}/read")).Status.Should().Be(204);
        (await user.PostAsync($"{Url}/read-all")).Status.Should().Be(204);
        await RoleAsync(user, SystemRoles.Manager);
        (await TypesAsync(user)).Should().HaveCount(3);
        (await UnreadAsync(user)).Should().Be(1, "what was hidden was not marked as read");
    }

    [Fact] // R-6, FR-10-031
    public async Task A_lost_branch_hides_its_notifications()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Manager, branches: [pharmacy.BranchId, pharmacy.OtherBranchId]);
        await TellAsync("LOW_STOCK", pharmacy.OtherBranchId);
        await TellAsync("NEAR_EXPIRY", pharmacy.BranchId);

        await pharmacy.ExecuteAsync("DELETE FROM identity.user_branches WHERE user_id = @u AND branch_id = @b", ("u", user.Id), ("b", pharmacy.OtherBranchId));

        (await TypesAsync(user)).Should().Equal("NEAR_EXPIRY");
        (await user.GetAsync($"{Url}?branchId={pharmacy.OtherBranchId}")).Items().Should().BeEmpty();
        (await UnreadAsync(user)).Should().Be(1);
    }

    [Fact] // R-6: a type about several kinds of documents asks for the permission of its kind
    public async Task The_permission_of_the_document_counts()
    {
        var user = await pharmacy.CustomUserAsync("notifications.read", "inventory.adjustments.approve", "inventory.stocktakes.approve");
        await TellAsync("ADJUSTMENT_PENDING_APPROVAL", pharmacy.BranchId);
        await TellAsync("ADJUSTMENT_PENDING_APPROVAL", pharmacy.BranchId, "inventory.stocktakes.approve");
        (await UnreadAsync(user)).Should().Be(2);

        await pharmacy.ExecuteAsync("DELETE FROM identity.role_permissions WHERE permission_code = 'inventory.stocktakes.approve' AND role_id = (SELECT role_id FROM identity.user_roles WHERE user_id = @u)", ("u", user.Id));

        (await UnreadAsync(user)).Should().Be(1);
    }
}
