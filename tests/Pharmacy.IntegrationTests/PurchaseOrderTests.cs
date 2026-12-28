using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Orders;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-09, US-05-10 and US-05-11. Receiving is in <see cref="OrderReceivingTests"/>; another organization (AC4 of each) in <see cref="OtherOrganizationTests"/>.</summary>
public sealed class PurchaseOrderTests(TestPharmacy pharmacy) : PurchaseOrderTest(pharmacy)
{
    private async Task<Guid> SupplierWithLimitAsync(decimal? limit, decimal owed = 0)
    {
        var supplier = Ok(await Pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = $"Supplier {Guid.NewGuid():N}", creditLimit = limit }), 201).Id;
        if (owed != 0)
        {
            var actor = new Actor(Pharmacy.OwnerId, Pharmacy.OrganizationId, Guid.NewGuid(), "Test", new HashSet<string>(), new HashSet<string>(), true, [], false, "test");
            // In the other branch: the limit is that of the organization.
            await Pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
            {
                await SupplierLedger.AppendAsync(s, actor, new(Pharmacy.OtherBranchId, supplier, LedgerEntryType.OpeningBalance, owed, null, null, "N-1", Today, DateTimeOffset.UtcNow));
                return Result.Success();
            });
        }

        return supplier;
    }

    [Fact] // US-05-09-AC1, TS-05-041
    public async Task A_draft_has_a_number_and_the_expected_total()
    {
        var (a, b) = (await MedicineAsync(20), await MedicineAsync(10));

        var created = Ok(await CreateAsync(new { supplierId = Supplier, expectedDeliveryDate = Date(Today), notes = " by phone ", lines = new[] { Ordered(a, 10, 120.0000m, 1), Ordered(b, 4, 50.0000m) } }), 201);

        created["number"].GetString().Should().MatchRegex($"^CAI01-PO-{Today.Year}-[0-9]{{6}}$");
        (created["status"].GetString(), created["totalAmount"].GetDecimal(), created["notes"].GetString(), created["expectedDeliveryDate"].GetString()).Should().Be(("Draft", 1400.00m, "by phone", Date(Today)));
        Lines(created).Select(l => (l.GetProperty("medicine").GetProperty("id").GetGuid(), l.GetProperty("packSize").GetInt32(), l.GetProperty("orderedPacks").GetInt32(), l.GetProperty("expectedBonusPacks").GetInt32(),
            l.GetProperty("lineAmount").GetDecimal(), l.GetProperty("outstandingPacks").GetInt32())).Should().Equal((a, 20, 10, 1, 1200.00m, 10), (b, 10, 4, 0, 200.00m, 4));
        (await OrderAsync(created.Id)).Text.Should().Be(created.Text);

        var item = (await Keeper.GetAsync($"{Orders}?supplierId={Supplier}&status=Draft&medicineId={a}&number={created["number"].GetString()![^6..]}"))["items"].EnumerateArray().Should().ContainSingle().Subject;
        (item.GetProperty("id").GetGuid(), item.GetProperty("lineCount").GetInt32(), item.GetProperty("totalAmount").GetDecimal()).Should().Be((created.Id, 2, 1400.00m));
        (await Keeper.GetAsync($"{Orders}?status=Open")).FieldError("status").Should().Be("COMMON.INVALID_ENUM");
    }

    [Fact] // CS-11
    public async Task The_same_request_creates_one_order()
    {
        var (order, key) = (Order(Ordered(await MedicineAsync())), Guid.NewGuid().ToString());
        (await Keeper.PostAsync(Orders, order)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => CreateAsync(order, key: key)));

        answers.Should().OnlyContain(a => a.Status == 201);
        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        answers.Select(a => a.ETag).Distinct().Should().ContainSingle().Which.Should().Be((await OrderAsync(answers[0].Id)).ETag);
        static int Number(ApiResponse o) => int.Parse(o["number"].GetString()![^6..], CultureInfo.InvariantCulture);
        Number(Ok(await CreateAsync(order), 201)).Should().Be(Number(answers[0]) + 1);
    }

    [Fact] // US-05-09-AC2, TS-05-042, VR-05-021, VR-05-022
    public async Task Wrong_fields_are_all_reported_and_nothing_is_saved()
    {
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        var before = await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.purchase_orders");

        var refused = await CreateAsync(new
        {
            expectedDeliveryDate = Date(Today.AddDays(-1)), notes = new string('x', 1001),
            lines = new[] { Ordered(medicine, 0), Ordered(medicine, 100_001, 0), Ordered(other, bonus: -1, cost: 1.00001m), new { } }.Concat(Enumerable.Repeat(Ordered(Guid.NewGuid()), 1)).ToArray(),
        });

        Refused(refused, 400, "COMMON.VALIDATION_FAILED");
        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().BeEquivalentTo(
        [
            ("supplierId", "COMMON.REQUIRED"), ("expectedDeliveryDate", "PROCUREMENT.EXPECTED_DATE_INVALID"), ("notes", "COMMON.TOO_LONG"), ("lines[0].orderedPacks", "PROCUREMENT.INVALID_QUANTITY"),
            ("lines[1].medicineId", "PROCUREMENT.PURCHASE_ORDER_DUPLICATE_MEDICINE"), ("lines[1].orderedPacks", "PROCUREMENT.INVALID_QUANTITY"), ("lines[1].expectedUnitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST"),
            ("lines[2].expectedBonusPacks", "PROCUREMENT.INVALID_QUANTITY"), ("lines[2].expectedUnitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST"), ("lines[3].medicineId", "COMMON.REQUIRED"),
            ("lines[3].orderedPacks", "PROCUREMENT.INVALID_QUANTITY"),
        ]);
        (await CreateAsync(Order([.. Enumerable.Range(0, 501).Select(_ => Ordered(Guid.NewGuid()))]))).FieldError("lines").Should().Be("PROCUREMENT.LINE_LIMIT_EXCEEDED");
        (await CreateAsync(Order(Ordered(Guid.NewGuid())))).Status.Should().Be(404);
        (await CreateAsync(Order(Guid.NewGuid(), Ordered(medicine)))).Status.Should().Be(404);
        await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{other}/deactivate", new { reason = "Withdrawn" });
        Refused(await CreateAsync(Order(Ordered(medicine), Ordered(other))), 422, "PROCUREMENT.MEDICINE_INACTIVE");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.purchase_orders")).Should().Be(before);
    }

    [Fact] // FR-05-026
    public async Task The_last_purchase_cost_is_the_default_for_those_who_may_see_it()
    {
        var (bought, never) = (await MedicineAsync(20), await MedicineAsync());
        Ok(await Keeper.PostAsync($"{Receipts}/{(await DraftAsync(Line(bought))).Id}/post", key: Guid.NewGuid().ToString())); // 4.4045 a unit

        Lines(await CreatedAsync(Ordered(bought, cost: null)))[0].GetProperty("expectedUnitCostPerPack").GetDecimal().Should().Be(88.0900m);
        (await CreateAsync(Order(Ordered(bought), Ordered(never, cost: null)))).FieldError("lines[1].expectedUnitCostPerPack").Should().Be("PROCUREMENT.INVALID_UNIT_COST");

        // Every role that writes orders may see costs, so this user exists only here.
        var actor = new Actor(Keeper.Id, Pharmacy.OrganizationId, Guid.NewGuid(), "Test", new HashSet<string>(), new HashSet<string> { "procurement.purchase-orders.create" }, false,
            [new ActorBranch(Pharmacy.BranchId, "CAI01", "Main", "Africa/Cairo", true)], false, "test");
        var refused = await Pharmacy.Factory.Services.GetRequiredService<PurchaseOrderDraftService>().CreateAsync(actor, Pharmacy.BranchId, new PurchaseOrderInput(Supplier, null, null, [new(bought, 1, null, null)]),
            new IdempotentRequest(Pharmacy.OrganizationId, Keeper.Id, Guid.NewGuid(), "test", [1]), CancellationToken.None);
        refused.Error!.FieldErrors!["lines[0].expectedUnitCostPerPack"].Should().Equal("PROCUREMENT.INVALID_UNIT_COST");
    }

    [Fact] // US-05-09, E-14
    public async Task Only_a_draft_is_edited_and_only_in_the_version_that_was_seen()
    {
        var (a, b, supplier) = (await MedicineAsync(), await MedicineAsync(), await SupplierAsync());
        var draft = Ok(await CreateAsync(Order(supplier, Ordered(a))), 201);
        var url = $"{Orders}/{draft.Id}";
        (await Keeper.PutAsync(url, Order(supplier))).Status.Should().Be(428);

        var edited = Ok(await Keeper.PutAsync(url, Order(supplier, Ordered(b, 3, 10), Ordered(a, 1, 5)), draft.ETag));

        (edited["totalAmount"].GetDecimal(), edited["number"].GetString()).Should().Be((35m, draft["number"].GetString()));
        (await Keeper.PutAsync(url, Order(supplier), draft.ETag)).Status.Should().Be(412);
        await DeactivateSupplierAsync(supplier);
        edited = Ok(await Keeper.PutAsync(url, Order(supplier, Ordered(a)), edited.ETag));
        Refused(await DoAsync(draft.Id, "submit", Keeper), 422, "PROCUREMENT.SUPPLIER_INACTIVE");
        Refused(await CreateAsync(Order(supplier, Ordered(a))), 422, "PROCUREMENT.SUPPLIER_INACTIVE");
        Ok(await Keeper.PutAsync(url, Order(Ordered(a)), edited.ETag));
        var submitted = Ok(await DoAsync(draft.Id, "submit", Keeper));
        Refused(await Keeper.PutAsync(url, Order(Ordered(a)), submitted.ETag), 409, "PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION");
    }

    [Fact] // US-05-10-AC1, TS-05-045
    public async Task An_order_above_the_threshold_and_the_credit_limit_waits_for_another_person()
    {
        var (medicine, supplier) = (await MedicineAsync(), await SupplierWithLimitAsync(2000.00m, owed: 400.00m));
        await WithAsync(BranchSettings, "PurchaseOrderApprovalThreshold", "1000.00", "0.00", async () =>
        {
            var small = Ok(await DoAsync(Ok(await CreateAsync(Order(supplier, Ordered(medicine, 5))), 201).Id, "submit", Keeper));
            (small["status"].GetString(), small["approvalMode"].GetString(), small["approvedBy"].ValueKind).Should().Be(("Approved", "BelowThreshold", JsonValueKind.Null));
            (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_APPROVED", small.Id)).Should().Be(1);
            (await NotifiedAsync(Manager, "PO_PENDING_APPROVAL", small.Id)).Should().Be(0);

            var id = Ok(await CreateAsync(Order(supplier, Ordered(medicine, 12))), 201).Id;
            var refused = await DoAsync(id, "submit");
            Refused(refused, 422, "PROCUREMENT.CREDIT_LIMIT_ACKNOWLEDGEMENT_REQUIRED");
            refused["credit"].EnumerateObject().Select(p => (p.Name, p.Value.GetDecimal())).Should().Equal(("balance", 400m), ("openOrders", 500m), ("order", 1200m), ("projected", 2100m), ("limit", 2000m));
            (await OrderAsync(id))["status"].GetString().Should().Be("Draft");

            var submitted = Ok(await DoAsync(id, "submit", Keeper, new { acknowledgeCreditLimit = true }));
            (submitted["status"].GetString(), submitted["submittedBy"].GetGuid(), submitted["creditLimitAcknowledgedBy"].GetGuid(), submitted["approvalMode"].ValueKind).Should().Be(("Submitted", Keeper.Id, Keeper.Id, JsonValueKind.Null));
            (await NotifiedAsync(Manager, "PO_PENDING_APPROVAL", id), await NotifiedAsync(Pharmacy.Owner, "PO_PENDING_APPROVAL", id), await NotifiedAsync(Keeper, "PO_PENDING_APPROVAL", id)).Should().Be((1, 1, 0));
            (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_SUBMITTED", id)).Should().Be(1);

            (await DoAsync(id, "approve", ifMatch: "\"1\"")).Status.Should().Be(412);
            var approved = Ok(await DoAsync(id, "approve", ifMatch: submitted.ETag));
            (approved["status"].GetString(), approved["approvalMode"].GetString(), approved["approvedBy"].GetGuid()).Should().Be(("Approved", "Manual", Manager.Id));
            (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_APPROVED", id)).Should().Be(1);
            (await NotifiedAsync(Keeper, "PO_APPROVED", id), await NotifiedAsync(Manager, "PO_APPROVED", id)).Should().Be((1, 0));
            Refused(await DoAsync(id, "approve"), 409, "PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION");
        });
    }

    [Fact] // FR-05-030: the storekeeper submits, but does not learn what the pharmacy owes or may owe
    public async Task Who_may_not_see_the_ledger_is_told_only_that_the_limit_is_exceeded()
    {
        var (medicine, supplier) = (await MedicineAsync(), await SupplierWithLimitAsync(900.50m, owed: 123.45m));
        var id = Ok(await CreateAsync(Order(supplier, Ordered(medicine))), 201).Id;

        var refused = await DoAsync(id, "submit", Keeper);

        Refused(refused, 422, "PROCUREMENT.CREDIT_LIMIT_ACKNOWLEDGEMENT_REQUIRED");
        refused.Body.EnumerateObject().Select(p => p.Name).Should().NotContain("credit");
        var answers = refused.Text + Ok(await DoAsync(id, "submit", Keeper, new { acknowledgeCreditLimit = true })).Text + (await Keeper.GetAsync($"{Orders}/{id}")).Text;
        answers.Should().NotContainAny("900.5", "123.45", "creditLimit\"");
    }

    [Fact] // US-05-10-AC2, TS-05-046
    public async Task A_blocked_limit_cannot_be_acknowledged_even_by_two_orders_at_once()
    {
        var medicine = await MedicineAsync();
        await WithAsync("/api/v1/settings/organization", "SupplierCreditLimitMode", "Block", "Warn", () => WithAsync(BranchSettings, "PurchaseOrderApprovalThreshold", "5000.00", "0.00", async () =>
        {
            var supplier = await SupplierWithLimitAsync(1000.00m);
            var tooMuch = Ok(await CreateAsync(Order(supplier, Ordered(medicine, 11))), 201);
            Refused(await DoAsync(tooMuch.Id, "submit", body: new { acknowledgeCreditLimit = true }), 422, "PROCUREMENT.CREDIT_LIMIT_EXCEEDED");
            (await OrderAsync(tooMuch.Id)).Text.Should().Be(tooMuch.Text);
            (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_SUBMITTED", tooMuch.Id)).Should().Be(0);

            for (var i = 0; i < 4; i++)
            {
                supplier = await SupplierWithLimitAsync(1000.00m);
                var orders = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CreateAsync(Order(supplier, Ordered(medicine, 10)))));

                var answers = await Task.WhenAll(orders.Select(o => DoAsync(o.Id, "submit", Keeper)));

                answers.Select(a => a.Status).Should().BeEquivalentTo([200, 422, 422, 422], "exactly the limit is allowed, once");
            }

            Ok(await DoAsync(Ok(await CreateAsync(Order(await SupplierWithLimitAsync(null, owed: 9999), Ordered(medicine))), 201).Id, "submit", Keeper)); // no limit, no check
        }));
    }

    [Fact] // US-05-10-AC2, FR-05-028, BR-G-28
    public async Task Whoever_wrote_or_submitted_the_order_does_not_approve_it()
    {
        var medicine = await MedicineAsync();
        var second = await Pharmacy.UserAsync(SystemRoles.Manager);

        var own = Ok(await CreateAsync(Order(Ordered(medicine)), Manager), 201);
        Ok(await DoAsync(own.Id, "submit", second));
        Refused(await DoAsync(own.Id, "approve"), 403, "PROCUREMENT.SELF_APPROVAL_NOT_ALLOWED");
        Refused(await DoAsync(own.Id, "approve", second), 403, "PROCUREMENT.SELF_APPROVAL_NOT_ALLOWED");
        Refused(await DoAsync(own.Id, "approve", Keeper), 403, "IDENTITY.PERMISSION_DENIED");
        (await OrderAsync(own.Id))["status"].GetString().Should().Be("Submitted");
        Ok(await DoAsync(own.Id, "approve", Pharmacy.Owner));

        var edited = await CreatedAsync(Ordered(medicine));
        Ok(await Manager.PutAsync($"{Orders}/{edited.Id}", Order(Ordered(medicine, 99)), edited.ETag));
        Ok(await DoAsync(edited.Id, "submit", Keeper));
        Refused(await DoAsync(edited.Id, "approve"), 403, "PROCUREMENT.SELF_APPROVAL_NOT_ALLOWED");
        Ok(await DoAsync(edited.Id, "approve", second));
    }

    [Fact] // FR-05-027, FR-05-029
    public async Task A_rejected_order_is_a_draft_again()
    {
        Refused(await DoAsync((await CreatedAsync()).Id, "submit", Keeper), 422, "PROCUREMENT.PURCHASE_ORDER_NO_LINES");
        var order = await SubmittedAsync(Ordered(await MedicineAsync()));
        (await DoAsync(order.Id, "reject", body: new { reason = "too much" })).FieldError("reason").Should().Be("PROCUREMENT.REASON_REQUIRED");

        var rejected = Ok(await DoAsync(order.Id, "reject", body: new { reason = Reason }));

        (rejected["status"].GetString(), rejected["rejectionReason"].GetString(), rejected["rejectedBy"].GetGuid(), rejected["submittedBy"].ValueKind).Should().Be(("Draft", Reason, Manager.Id, JsonValueKind.Null));
        (await NotifiedAsync(Keeper, "PO_REJECTED", order.Id), await NotifiedAsync(Manager, "PO_REJECTED", order.Id)).Should().Be((1, 0));
        (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_REJECTED", order.Id)).Should().Be(1);
        Refused(await DoAsync(order.Id, "reject", body: new { reason = Reason }), 409, "PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION");
        Ok(await DoAsync(order.Id, "submit", Keeper))["rejectionReason"].ValueKind.Should().Be(JsonValueKind.Null);
        Ok(await DoAsync(order.Id, "approve"));
    }

    [Fact] // FR-05-028, FR-05-029: a decision is made once
    public async Task Of_an_approval_a_rejection_and_a_cancellation_at_the_same_moment_the_result_is_consistent()
    {
        var medicine = await MedicineAsync();
        for (var i = 0; i < 6; i++)
        {
            var order = await SubmittedAsync(Ordered(medicine));

            var answers = await Task.WhenAll(DoAsync(order.Id, "approve", ifMatch: order.ETag), DoAsync(order.Id, "reject", Pharmacy.Owner, new { reason = Reason }, order.ETag), DoAsync(order.Id, "cancel", Pharmacy.Owner, new { reason = Reason }, order.ETag));

            answers.Count(a => a.Status == 200).Should().Be(1);
            answers.Where(a => a.Status != 200).Should().OnlyContain(a => a.Status == 409 || a.Status == 412);
            (await OrderAsync(order.Id))["status"].GetString().Should().Be(answers.Single(a => a.Status == 200)["status"].GetString());
        }
    }

    [Fact] // US-05-11-AC1, TS-05-049 (closing: OrderReceivingTests)
    public async Task An_order_without_receipts_is_cancelled_with_a_reason()
    {
        var medicine = await MedicineAsync();
        foreach (var order in new[] { await CreatedAsync(Ordered(medicine)), await SubmittedAsync(Ordered(medicine)), await ApprovedAsync(Ordered(medicine)) })
        {
            (await DoAsync(order.Id, "cancel", body: new { reason = "short" })).FieldError("reason").Should().Be("PROCUREMENT.REASON_REQUIRED");
            Refused(await DoAsync(order.Id, "cancel", Keeper, new { reason = Reason }), 403, "IDENTITY.PERMISSION_DENIED");
            Refused(await DoAsync(order.Id, "close", body: new { reason = Reason }), 409, "PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION");

            var cancelled = Ok(await DoAsync(order.Id, "cancel", body: new { reason = Reason }));

            (cancelled["status"].GetString(), cancelled["cancellationReason"].GetString(), cancelled["cancelledBy"].GetGuid()).Should().Be(("Cancelled", Reason, Manager.Id));
            (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_CANCELLED", order.Id)).Should().Be(1);
            (await NotifiedAsync(Keeper, "PO_CANCELLED", order.Id)).Should().Be(1);
            foreach (var step in new[] { "submit", "approve", "reject", "cancel", "close" })
            {
                Refused(await DoAsync(order.Id, step, body: new { reason = Reason }), 409, "PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION");
            }
        }
    }

    [Fact] // US-05-09-AC3, US-05-10-AC3, US-05-11-AC3, TS-05-043, TS-05-047, TS-05-051 (CS-07); every role and route: AuthorizationTests
    public async Task An_order_belongs_to_its_branch()
    {
        var order = await SubmittedAsync(Ordered(await MedicineAsync()));
        var elsewhere = $"/api/v1/branches/{Pharmacy.OtherBranchId}/purchase-orders";
        var cashier = await Pharmacy.UserAsync(SystemRoles.Cashier);

        Refused(await Manager.GetAsync($"{elsewhere}/{order.Id}"), 403, "IDENTITY.BRANCH_ACCESS_DENIED");
        Refused(await cashier.GetAsync(Orders), 403, "IDENTITY.PERMISSION_DENIED");
        Refused(await Pharmacy.Owner.GetAsync($"{elsewhere}/{order.Id}"), 404, "COMMON.NOT_FOUND");
        foreach (var step in new[] { "submit", "approve", "reject", "cancel", "close" })
        {
            Refused(await Pharmacy.Owner.PostAsync($"{elsewhere}/{order.Id}/{step}", new { reason = Reason }), 404, "COMMON.NOT_FOUND");
            Refused(await cashier.PostAsync($"{Orders}/{order.Id}/{step}", new { reason = Reason }), 403, "IDENTITY.PERMISSION_DENIED");
        }

        (await OrderAsync(order.Id)).Text.Should().Be(order.Text);
    }
}
