using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-10: what happens in purchasing, stock and the cash drawers reaches the people who have to know it, once.</summary>
public sealed class OperationalNotificationTests(TestPharmacy pharmacy) : PurchaseOrderTest(pharmacy)
{
    private const string Pending = "ADJUSTMENT_PENDING_APPROVAL";

    private static string Key() => Guid.NewGuid().ToString();

    private static async Task<JsonElement> OnlyAsync(TestUser user, string type, Guid entity)
        => (await user.GetAsync($"/api/v1/notifications?limit=100&type={type}"))["items"].EnumerateArray().Single(n => n.GetProperty("entity").GetProperty("id").GetGuid() == entity);

    /// <summary>A submitted document over the value that one person may post alone (1,000.00).</summary>
    private async Task<ApiResponse> SubmittedAsync(string kind, object line, TestUser? user = null)
    {
        var url = $"/api/v1/branches/{Pharmacy.BranchId}/inventory/{kind}";
        var draft = Ok(await (user ?? Keeper).PostAsync(url, kind == "write-offs" ? new { type = "Damaged", lines = new[] { line } } : new { lines = new[] { line } }), 201);
        return Ok(await (user ?? Keeper).PostAsync($"{url}/{draft.Id}/submit", key: Key()));
    }

    private async Task<Guid> ExpensiveBatchAsync() => await Pharmacy.BatchAsync(await MedicineAsync(), 40, cost: 500m);

    [Fact] // US-10-10-AC1, TS-10-058, FR-10-027: PO_APPROVED to the submitter, PO_RECEIVED to those who pay and manage
    public async Task An_order_tells_its_submitter_and_a_receipt_the_manager_and_the_accountant()
    {
        var (accountant, elsewhere) = (await Pharmacy.UserAsync(SystemRoles.Accountant), await Pharmacy.UserAsync(SystemRoles.Accountant, branches: Pharmacy.OtherBranchId));
        var medicine = await MedicineAsync();
        var order = await ApprovedAsync(Ordered(medicine, 60));
        (await NotifiedAsync(Keeper, "PO_APPROVED", order.Id), await NotifiedAsync(Manager, "PO_APPROVED", order.Id)).Should().Be((1, 0));

        var draft = Ok(await Manager.PostAsync(Receipts, new { supplierId = Supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order.Id, lines = new[] { Line(medicine, paid: 4, bonus: 0, cost: 100, discount: 0) } }), 201);
        (await NotifiedAsync(accountant, "PO_RECEIVED", order.Id)).Should().Be(0, "a draft receives nothing");
        var key = Key();
        var posted = Ok(await Keeper.PostAsync($"{Receipts}/{draft.Id}/post", key: key));
        Ok(await Keeper.PostAsync($"{Receipts}/{draft.Id}/post", key: key)); // the same request again

        var told = await OnlyAsync(accountant, "PO_RECEIVED", order.Id);
        (told.GetProperty("severity").GetString(), told.GetProperty("parameters").GetProperty("orderNumber").GetString(), told.GetProperty("parameters").GetProperty("receiptNumber").GetString())
            .Should().Be(("Information", order["number"].GetString(), posted["number"].GetString()));
        (await NotifiedAsync(Manager, "PO_RECEIVED", order.Id), await NotifiedAsync(Keeper, "PO_RECEIVED", order.Id), await NotifiedAsync(elsewhere, "PO_RECEIVED", order.Id)).Should().Be((1, 0, 0));

        var second = Ok(await Keeper.PostAsync(Receipts, new { supplierId = Supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order.Id, lines = new[] { Line(medicine, "B2", paid: 1, bonus: 0, cost: 100, discount: 0) } }), 201);
        Ok(await Manager.PostAsync($"{Receipts}/{second.Id}/post", key: Key()));
        (await NotifiedAsync(accountant, "PO_RECEIVED", order.Id), await NotifiedAsync(Manager, "PO_RECEIVED", order.Id)).Should().Be((2, 1), "each receipt is an event, and nobody is told what they did themselves");
    }

    [Fact] // US-10-10-AC1: a receipt without an order says nothing
    public async Task A_receipt_without_an_order_tells_nobody()
    {
        var draft = await DraftAsync(Line(await MedicineAsync()));
        Ok(await Keeper.PostAsync($"{Receipts}/{draft.Id}/post", key: Key()));

        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE type = 'PO_RECEIVED' AND event_key = @r", ("r", draft.Id.ToString()))).Should().Be(0);
    }

    [Theory] // US-10-10-AC1, BR-10-011: only who may approve this kind of document
    [InlineData("adjustments", "inventory.adjustments.approve", "StockAdjustment")]
    [InlineData("write-offs", "inventory.write-offs.approve", "WriteOff")]
    public async Task A_document_that_waits_tells_those_who_may_approve_it(string kind, string permission, string entity)
    {
        var approver = await Pharmacy.CustomUserAsync("notifications.read", permission);
        var others = await Pharmacy.CustomUserAsync("notifications.read", "inventory.stocktakes.approve");
        var batch = await ExpensiveBatchAsync();
        object line = kind == "write-offs" ? new { batchId = batch, quantity = 5, note = "Broken during delivery" } : new { batchId = batch, direction = "Decrease", quantity = 5, reasonCode = "TheftOrLoss" };

        var waiting = await SubmittedAsync(kind, line);
        waiting["status"].GetString().Should().Be("PendingApproval");
        var told = await OnlyAsync(Manager, Pending, waiting.Id);
        told.GetProperty("entity").GetProperty("type").GetString().Should().Be(entity);
        told.GetProperty("parameters").GetProperty("documentNumber").GetString().Should().Be(waiting["number"].GetString());
        (await NotifiedAsync(Pharmacy.Owner, Pending, waiting.Id), await NotifiedAsync(approver, Pending, waiting.Id)).Should().Be((1, 1));
        (await NotifiedAsync(others, Pending, waiting.Id), await NotifiedAsync(Keeper, Pending, waiting.Id)).Should().Be((0, 0), "they cannot approve it");

        var own = await SubmittedAsync(kind, line, Manager);
        (await NotifiedAsync(Manager, Pending, own.Id), await NotifiedAsync(Pharmacy.Owner, Pending, own.Id)).Should().Be((0, 1), "nobody approves their own document");
    }

    [Fact] // US-10-10-AC1: posted at once, so nobody has to decide
    public async Task A_small_document_tells_nobody()
    {
        var posted = await SubmittedAsync("adjustments", new { batchId = await Pharmacy.BatchAsync(await MedicineAsync(), 40, cost: 1), direction = "Decrease", quantity = 1, reasonCode = "TheftOrLoss" });

        posted["status"].GetString().Should().Be("Posted");
        (await NotifiedAsync(Manager, Pending, posted.Id)).Should().Be(0);
    }

    private Task<Result> PublishAsync(string? eventKey, bool commit = true, string? permission = null, Guid? order = null)
        => Pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await Pharmacy.Factory.Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new NotificationRequested(s.Transaction!, Pharmacy.OrganizationId, Pharmacy.BranchId,
                NotificationType.PurchaseOrderReceived, new Dictionary<string, object?> { ["orderNumber"] = "PO-1" }, "PurchaseOrder", order, EventKey: eventKey, Permission: permission));
            return commit ? Result.Success() : Result.Failure(new Error("TEST", "Rolled back.", ErrorKind.Conflict));
        });

    [Fact] // US-10-10-AC1, FR-10-027, SPEC-10 §13 case 5: each event at most once, however late or often it comes
    public async Task An_event_is_told_once_also_in_parallel_and_days_later()
    {
        var (order, key) = (Guid.NewGuid(), Key());
        await PublishAsync(key, commit: false, order: order);
        (await NotifiedAsync(Manager, "PO_RECEIVED", order)).Should().Be(0, "it was rolled back");

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => PublishAsync(key, order: order)));
        await Pharmacy.ExecuteAsync("UPDATE platform.notifications SET created_at = created_at - interval '5 days' WHERE event_key = @k", ("k", key));
        await PublishAsync(key, order: order);
        (await NotifiedAsync(Manager, "PO_RECEIVED", order)).Should().Be(1);

        await PublishAsync(Key(), order: order);
        (await NotifiedAsync(Manager, "PO_RECEIVED", order)).Should().Be(2, "another event");
    }

    [Fact] // US-10-10-AC2, TS-10-059: an event that asks for something its type does not know is refused with everything around it
    public async Task A_wrong_event_and_a_wrong_filter_leave_nothing_behind()
    {
        var before = await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications");

        await ((Func<Task>)(() => PublishAsync(Key(), permission: "notifications.read"))).Should().ThrowAsync<ArgumentException>();
        var refused = await Manager.GetAsync("/api/v1/notifications?limit=0&status=Nope");

        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications")).Should().Be(before);
    }

    [Fact] // US-10-10-AC3, TS-10-060, BR-10-008
    public async Task Without_the_permission_or_the_branch_nothing_is_delivered_or_shown()
    {
        var silent = await Pharmacy.CustomUserAsync("procurement.purchase-orders.read"); // may read orders but no notifications
        var elsewhere = await Pharmacy.UserAsync(SystemRoles.Manager, branches: Pharmacy.OtherBranchId);
        var order = Guid.NewGuid();
        await PublishAsync(Key(), order: order);

        (await NotifiedAsync(silent, "PO_RECEIVED", order), await NotifiedAsync(elsewhere, "PO_RECEIVED", order), await NotifiedAsync(Manager, "PO_RECEIVED", order)).Should().Be((0, 0, 1));
        (await silent.GetAsync("/api/v1/notifications")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var id = (await OnlyAsync(Manager, "PO_RECEIVED", order)).GetProperty("id").GetGuid();
        (await elsewhere.PostAsync($"/api/v1/notifications/{id}/read")).Code.Should().Be("NOTIFICATIONS.NOT_FOUND");
    }
}

/// <summary>US-10-10: a stocktake waits for approval once for every time it is submitted.</summary>
public sealed class StocktakeNotificationTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    private Task<long> ToldAsync(TestUser user, Guid stocktake) => Pharmacy.ScalarAsync<long>("""
        SELECT count(*) FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id
        WHERE n.type = 'ADJUSTMENT_PENDING_APPROVAL' AND n.entity_type = 'Stocktake' AND n.entity_id = @e AND r.user_id = @u
        """, ("e", stocktake), ("u", user.Id));

    [Fact] // US-10-10-AC1, BR-10-011
    public async Task A_finished_count_tells_the_approvers_who_did_not_count()
    {
        var helper = await Pharmacy.UserAsync(SystemRoles.Manager);
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 10);
        var stocktake = (await StartedAsync(medicine)).Id;
        Ok(await CountAsync(stocktake, batch, 9, user: helper));
        Ok(await SubmitAsync(stocktake));
        (await ToldAsync(Manager, stocktake), await ToldAsync(Pharmacy.Owner, stocktake), await ToldAsync(helper, stocktake), await ToldAsync(Keeper, stocktake)).Should().Be((1, 1, 0, 0));

        var line = await LineOfAsync(stocktake, batch);
        var waiting = await Manager.GetAsync($"{Stocktakes}/{stocktake}");
        Ok(await Manager.PostAsync($"{Stocktakes}/{stocktake}/return-for-recount", new { lineIds = new[] { line }, reason = Reason }, waiting.ETag));
        Ok(await CountAsync(stocktake, batch, 10));
        Ok(await SubmitAsync(stocktake));
        (await ToldAsync(Manager, stocktake)).Should().Be(2, "it waits again");
    }
}
