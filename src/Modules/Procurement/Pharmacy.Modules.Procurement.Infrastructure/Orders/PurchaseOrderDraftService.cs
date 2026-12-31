using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <summary>Draft purchase orders (US-05-09), also from suggestions (US-05-22).</summary>
public sealed class PurchaseOrderDraftService(Db db, TimeProvider clock, ICatalogQueries catalog, IDocumentNumbers numbers, PurchaseOrderReader reader, PurchaseSuggestions suggestions)
{
    private sealed record PricedLine(OrderDraftLine Input, int PackSize, decimal UnitCost, decimal Amount);

    /// <summary>The order has its number from the start, so a repeated request must not create a second one.</summary>
    public async Task<Result<PurchaseOrderView>> CreateAsync(Actor actor, Guid branchId, PurchaseOrderInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var branch = actor.Branches.First(b => b.Id == branchId);
        var businessDate = new BusinessCalendar(clock).BusinessDateNow(branch.TimeZone);
        var draft = input.Validate(businessDate);
        if (!draft.IsSuccess)
        {
            return Result<PurchaseOrderView>.Failure(draft.Error!);
        }

        return await db.TransactOnceAsync(request, async s =>
        {
            if (await ReceiptDraftService.CheckSupplierAsync(s, actor, draft.Value!.SupplierId) is { } refused)
            {
                return Result<PurchaseOrderView>.Failure(refused);
            }

            var priced = await PriceAsync(s, actor, draft.Value.Lines);
            if (!priced.IsSuccess)
            {
                return Result<PurchaseOrderView>.Failure(priced.Error!);
            }

            return await InsertAsync(s, actor, branch, businessDate, draft.Value, priced.Value!);
        }, ct);
    }

    /// <summary>
    /// One draft for each supplier of the chosen suggestions; all of them or none. What is not suggested any more is refused, because
    /// somebody may have ordered it in the meantime. The packs may differ from the suggestion.
    /// </summary>
    public async Task<Result<SuggestedOrders>> CreateSuggestedAsync(Actor actor, Guid branchId, SuggestedOrdersInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var branch = actor.Branches.First(b => b.Id == branchId);
        var businessDate = new BusinessCalendar(clock).BusinessDateNow(branch.TimeZone);
        var checkedLines = input.Validate(businessDate);
        if (!checkedLines.IsSuccess)
        {
            return Result<SuggestedOrders>.Failure(checkedLines.Error!);
        }

        // Read before the transaction, on its own connections; judged inside it, so that a repeated request gets its first answer.
        var lines = checkedLines.Value!;
        var suggested = (await suggestions.ListAsync(actor, branchId, ct)).Value!.Items.Select(i => i.Medicine.Id).ToHashSet();
        return await db.TransactOnceAsync(request, async s =>
        {
            foreach (var supplierId in lines.Select(l => l.SupplierId).Distinct().Order())
            {
                if (await ReceiptDraftService.CheckSupplierAsync(s, actor, supplierId) is { } refused)
                {
                    return Result<SuggestedOrders>.Failure(refused with
                    {
                        FieldErrors = lines.Index().Where(l => l.Item.SupplierId == supplierId).ToDictionary(l => $"lines[{l.Index}].supplierId", string[] (_) => [refused.Code]),
                    });
                }
            }

            var priced = await PriceAsync(s, actor, [.. lines.Select(l => l.Line)]);
            var outdated = ReceiptErrors.Combine([.. lines.Index().Where(l => !suggested.Contains(l.Item.Line.MedicineId)).Select(l => ($"lines[{l.Index}].medicineId", PurchaseOrderErrors.NotSuggested))]);
            if ((priced.Error ?? outdated) is { } invalid)
            {
                return Result<SuggestedOrders>.Failure(invalid);
            }

            var orders = new List<SuggestedOrder>();
            foreach (var group in lines.Zip(priced.Value!, (l, p) => (l.SupplierId, Line: p)).GroupBy(l => l.SupplierId, l => l.Line))
            {
                var order = (await InsertAsync(s, actor, branch, businessDate, new OrderDraft(group.Key, null, null, []), [.. group])).Value!;
                orders.Add(new SuggestedOrder(order.Id, order.Number, order.Supplier, order.Lines.Count, order.TotalAmount));
            }

            return Result<SuggestedOrders>.Success(new SuggestedOrders(orders));
        }, ct);
    }

    private async Task<Result<PurchaseOrderView>> InsertAsync(DbSession s, Actor actor, ActorBranch branch, DateOnly businessDate, OrderDraft draft, IReadOnlyList<PricedLine> lines)
    {
        var id = Guid.CreateVersion7();
        var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branch.Id, branch.Code, "PO", businessDate.Year, s.Ct);
        await s.ExecuteAsync("""
            INSERT INTO procurement.purchase_orders (id, organization_id, branch_id, supplier_id, status, number, expected_delivery_date, notes, total_amount, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @o, @b, @supplier, 'Draft', @number, @date, @notes, @total, @now, @u, @now, @u)
            """, [("number", number), .. Header(actor, branch.Id, id, draft, lines)]);
        return await SaveLinesAsync(s, actor, branch.Id, id, lines);
    }

    /// <summary>Replaces the header and all lines. The lines take the present pack size of their medicine.</summary>
    public async Task<Result<PurchaseOrderView>> UpdateAsync(Actor actor, Guid branchId, Guid id, PurchaseOrderInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate(new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone));
        if (!draft.IsSuccess)
        {
            return Result<PurchaseOrderView>.Failure(draft.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            var before = await reader.LockAsync(s, actor, branchId, id);
            var refused = before is null ? PurchaseOrderErrors.NotFound
                : before.Status != "Draft" ? PurchaseOrderErrors.InvalidTransition(before.Status)
                : before.Etag != ifMatch ? Errors.Concurrency
                // A draft of a supplier that was deactivated can still be corrected (SPEC-05 E-14); submitting it is refused.
                : before.Supplier.Id != draft.Value!.SupplierId ? await ReceiptDraftService.CheckSupplierAsync(s, actor, draft.Value.SupplierId)
                : null;
            if (refused is not null)
            {
                return Result<PurchaseOrderView>.Failure(refused);
            }

            var priced = await PriceAsync(s, actor, draft.Value!.Lines);
            if (!priced.IsSuccess)
            {
                return Result<PurchaseOrderView>.Failure(priced.Error!);
            }

            await s.ExecuteAsync("DELETE FROM procurement.purchase_order_lines WHERE organization_id = @o AND purchase_order_id = @id", ("o", actor.OrganizationId), ("id", id));
            await s.ExecuteAsync("""
                UPDATE procurement.purchase_orders SET supplier_id = @supplier, expected_delivery_date = @date, notes = @notes, total_amount = @total, updated_at = @now, updated_by = @u,
                    edited_by = CASE WHEN @u = ANY(edited_by) THEN edited_by ELSE edited_by || @u END
                WHERE organization_id = @o AND branch_id = @b AND id = @id
                """, Header(actor, branchId, id, draft.Value, priced.Value!));
            return await SaveLinesAsync(s, actor, branchId, id, priced.Value!);
        }, ct);
    }

    private (string, object?)[] Header(Actor actor, Guid branchId, Guid id, OrderDraft draft, IReadOnlyList<PricedLine> lines) =>
    [
        ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("supplier", draft.SupplierId), ("date", draft.ExpectedDeliveryDate), ("notes", draft.Notes), ("total", lines.Sum(l => l.Amount)),
        ("now", clock.GetUtcNow()), ("u", actor.UserId),
    ];

    /// <summary>A missing cost is the last purchase cost, but only for a user who may see it: the answer shows it.</summary>
    private async Task<Result<IReadOnlyList<PricedLine>>> PriceAsync(DbSession s, Actor actor, IReadOnlyList<OrderDraftLine> lines)
    {
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. lines.Select(l => l.MedicineId)], s.Transaction, s.Ct);
        var problems = new List<(string, Error)>();
        var noCost = new List<(string, string)>();
        var priced = new List<PricedLine>(lines.Count);
        foreach (var (i, line) in lines.Index())
        {
            if (!medicines.TryGetValue(line.MedicineId, out var medicine) || !medicine.IsActive)
            {
                problems.Add(($"lines[{i}].medicineId", medicine is null ? ReceiptErrors.MedicineNotFound : ReceiptErrors.MedicineInactive));
                continue;
            }

            var cost = line.ExpectedUnitCostPerPack ?? (actor.Can("catalog.costs.read") ? medicine.LastPurchaseCost * medicine.PackSize : null);
            if (cost is not > 0)
            {
                noCost.Add(($"lines[{i}].expectedUnitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST"));
                continue;
            }

            priced.Add(new PricedLine(line, medicine.PackSize, cost.Value, OrderRules.LineAmount(line.OrderedPacks, cost.Value)));
        }

        var error = ReceiptErrors.Combine(problems) ?? (noCost.Count > 0 ? Errors.Validation([.. noCost]) : null);
        return error is null ? Result<IReadOnlyList<PricedLine>>.Success(priced) : Result<IReadOnlyList<PricedLine>>.Failure(error);
    }

    private async Task<Result<PurchaseOrderView>> SaveLinesAsync(DbSession s, Actor actor, Guid branchId, Guid id, IReadOnlyList<PricedLine> lines)
    {
        T[] Column<T>(Func<PricedLine, T> value) => [.. lines.Select(value)];
        await s.ExecuteAsync("""
            INSERT INTO procurement.purchase_order_lines (id, organization_id, purchase_order_id, line_no, medicine_id, pack_size, ordered_packs, expected_bonus_packs, expected_unit_cost_per_pack, line_amount)
            SELECT l.id, @o, @order, l.no, l.medicine, l.pack, l.ordered, l.bonus, l.cost, l.amount
            FROM unnest(@ids, @medicines, @packs, @ordered, @bonuses, @costs, @amounts) WITH ORDINALITY AS l (id, medicine, pack, ordered, bonus, cost, amount, no)
            """, ("o", actor.OrganizationId), ("order", id), ("ids", Column(_ => Guid.CreateVersion7())), ("medicines", Column(l => l.Input.MedicineId)), ("packs", Column(l => l.PackSize)),
            ("ordered", Column(l => l.Input.OrderedPacks)), ("bonuses", Column(l => l.Input.ExpectedBonusPacks)), ("costs", Column(l => l.UnitCost)), ("amounts", Column(l => l.Amount)));
        return Result<PurchaseOrderView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
    }
}
