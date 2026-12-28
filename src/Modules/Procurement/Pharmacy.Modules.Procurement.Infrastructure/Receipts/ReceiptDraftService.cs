using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Orders;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <summary>The draft can be posted; lines below the minimum shelf life still need a reason and the override permission.</summary>
public sealed record ReceiptValidation(IReadOnlyList<ShortShelfLife> ShelfLifeWarnings);

/// <summary>Draft goods receipts (US-05-04). A draft changes neither stock nor costs.</summary>
public sealed class ReceiptDraftService(Db db, TimeProvider clock, ISettingsReader settings, ICatalogQueries catalog, ReceiptReader reader)
{
    /// <summary>VR-04-001: the most that Inventory accepts in one line.</summary>
    private const int MaxBaseUnits = 1_000_000;

    private sealed record PricedLine(DraftLine Input, int PackSize, ReceiptLineAmounts Amounts);

    public async Task<Result<ReceiptView>> CreateAsync(Actor actor, Guid branchId, ReceiptInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate(BusinessDate(actor, branchId));
        if (!draft.IsSuccess)
        {
            return Result<ReceiptView>.Failure(draft.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            if ((await CheckSupplierAsync(s, actor, draft.Value!.SupplierId) ?? await OrderReceiving.CheckDraftAsync(s, actor, branchId, draft.Value, null)) is { } refused)
            {
                return Result<ReceiptView>.Failure(refused);
            }

            return await SaveAsync(s, actor, branchId, Guid.CreateVersion7(), draft.Value, """
                INSERT INTO procurement.goods_receipts (id, organization_id, branch_id, supplier_id, purchase_order_id, status, supplier_delivery_note_number, supplier_invoice_reference, supplier_delivery_date, notes,
                    total_net_amount, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @o, @b, @supplier, @order, 'Draft', @note, @reference, @date, @notes, @total, @now, @u, @now, @u)
                """);
        }, ct);
    }

    /// <summary>Replaces the header and all lines. The lines take the present pack size of their medicine.</summary>
    public async Task<Result<ReceiptView>> UpdateAsync(Actor actor, Guid branchId, Guid id, ReceiptInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate(BusinessDate(actor, branchId));
        if (!draft.IsSuccess)
        {
            return Result<ReceiptView>.Failure(draft.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            var before = await reader.LockAsync(s, actor, branchId, id);
            var refused = before is null ? ReceiptErrors.NotFound
                : before.Status != "Draft" ? ReceiptErrors.NotDraft
                : before.Etag != ifMatch ? Errors.Concurrency
                // A draft of a supplier that was deactivated can still be corrected (SPEC-05 E-14); posting it is refused.
                : before.Supplier.Id != draft.Value!.SupplierId ? await CheckSupplierAsync(s, actor, draft.Value.SupplierId)
                : null;
            refused ??= await OrderReceiving.CheckDraftAsync(s, actor, branchId, draft.Value!, before!.PurchaseOrder?.Id);
            if (refused is not null)
            {
                return Result<ReceiptView>.Failure(refused);
            }

            await DeleteLinesAsync(s, actor, id);
            return await SaveAsync(s, actor, branchId, id, draft.Value!, """
                UPDATE procurement.goods_receipts SET supplier_id = @supplier, purchase_order_id = @order, supplier_delivery_note_number = @note, supplier_invoice_reference = @reference, supplier_delivery_date = @date, notes = @notes,
                    total_net_amount = @total, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND branch_id = @b AND id = @id
                """);
        }, ct);
    }

    public Task<Result> DeleteAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var before = await reader.LockAsync(s, actor, branchId, id);
            if (before is not { Status: "Draft" })
            {
                return Result.Failure(before is null ? ReceiptErrors.NotFound : ReceiptErrors.NotDraft);
            }

            await DeleteLinesAsync(s, actor, id);
            await s.ExecuteAsync("DELETE FROM procurement.goods_receipts WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PROCUREMENT.RECEIPT_DRAFT_DELETED", "GoodsReceipt", id, before: new
            {
                supplierId = before.Supplier.Id, before.SupplierDeliveryNoteNumber, before.SupplierDeliveryDate, before.TotalNetAmount, lineCount = before.Lines.Count,
            }, branchId: branchId);
            return Result.Success();
        }, ct);

    /// <summary>Tells before the posting what it would refuse. What only Inventory knows, such as another expiry date of the same batch number, is found by the posting.</summary>
    public async Task<Result<ReceiptValidation>> ValidateAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        var (rules, businessDate) = (await ReceiptRules.LoadAsync(settings, actor, branchId, ct), BusinessDate(actor, branchId));
        var receipt = await reader.GetAsync(actor, branchId, id, ct);
        var refused = receipt.Error ?? (receipt.Value!.Status != "Draft" ? ReceiptErrors.NotDraft : ReceiptChecks.Blocking(receipt.Value, rules, businessDate));
        return refused is null
            ? Result<ReceiptValidation>.Success(new ReceiptValidation(ReceiptChecks.ShortDated(receipt.Value!, rules, businessDate)))
            : Result<ReceiptValidation>.Failure(refused);
    }

    private DateOnly BusinessDate(Actor actor, Guid branchId) => new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);

    internal static async Task<Error?> CheckSupplierAsync(DbSession s, Actor actor, Guid supplierId)
        => await SupplierService.LockActiveAsync(s, actor.OrganizationId, supplierId) switch
        {
            null => SupplierService.NotFound,
            false => ReceiptErrors.SupplierInactive,
            true => null,
        };

    private static Task<int> DeleteLinesAsync(DbSession s, Actor actor, Guid id)
        => s.ExecuteAsync("DELETE FROM procurement.goods_receipt_lines WHERE organization_id = @o AND goods_receipt_id = @id", ("o", actor.OrganizationId), ("id", id));

    /// <summary>Calculates the lines, writes the header with <paramref name="headerSql"/> and then the lines.</summary>
    private async Task<Result<ReceiptView>> SaveAsync(DbSession s, Actor actor, Guid branchId, Guid id, ReceiptDraft draft, string headerSql)
    {
        var priced = await PriceAsync(s, actor, draft.Lines);
        if (!priced.IsSuccess)
        {
            return Result<ReceiptView>.Failure(priced.Error!);
        }

        await s.ExecuteAsync(headerSql, ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("supplier", draft.SupplierId), ("order", draft.PurchaseOrderId), ("note", draft.SupplierDeliveryNoteNumber),
            ("reference", draft.SupplierInvoiceReference), ("date", draft.SupplierDeliveryDate), ("notes", draft.Notes), ("total", priced.Value!.Sum(l => l.Amounts.Net)), ("now", clock.GetUtcNow()), ("u", actor.UserId));
        await InsertLinesAsync(s, actor, id, draft.PurchaseOrderId, priced.Value!);
        return Result<ReceiptView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
    }

    private async Task<Result<IReadOnlyList<PricedLine>>> PriceAsync(DbSession s, Actor actor, IReadOnlyList<DraftLine> lines)
    {
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. lines.Select(l => l.MedicineId).Distinct()], s.Transaction, s.Ct);
        var problems = new List<(string, Error)>();
        var tooMany = new List<(string, string)>();
        var priced = new List<PricedLine>(lines.Count);
        foreach (var (i, line) in lines.Index())
        {
            if (!medicines.TryGetValue(line.MedicineId, out var medicine) || !medicine.IsActive)
            {
                problems.Add(($"lines[{i}].medicineId", medicine is null ? ReceiptErrors.MedicineNotFound : ReceiptErrors.MedicineInactive));
                continue;
            }

            var amounts = ReceiptLineAmounts.Calculate(line.PaidPacks, line.BonusPacks, line.UnitCostPerPack, line.DiscountPercent, medicine.PackSize);
            priced.Add(new PricedLine(line, medicine.PackSize, amounts));
            if (amounts.BaseUnits > MaxBaseUnits) tooMany.Add(($"lines[{i}].paidPacks", "PROCUREMENT.INVALID_QUANTITY"));
        }

        var error = ReceiptErrors.Combine(problems) ?? (tooMany.Count > 0 ? Errors.Validation([.. tooMany]) : null);
        return error is null ? Result<IReadOnlyList<PricedLine>>.Success(priced) : Result<IReadOnlyList<PricedLine>>.Failure(error);
    }

    private static Task<int> InsertLinesAsync(DbSession s, Actor actor, Guid receiptId, Guid? orderId, IReadOnlyList<PricedLine> lines)
    {
        T[] Column<T>(Func<PricedLine, T> value) => [.. lines.Select(value)];
        return s.ExecuteAsync("""
            INSERT INTO procurement.goods_receipt_lines (id, organization_id, goods_receipt_id, line_no, medicine_id, pack_size, batch_number, expiry_date, manufacture_date, paid_packs, bonus_packs,
                unit_cost_per_pack, discount_percent, gross_amount, discount_amount, net_amount, received_base_units, effective_unit_cost, shelf_life_override_reason, purchase_order_line_id)
            SELECT l.id, @o, @receipt, l.no, l.medicine, l.pack, l.batch, l.expiry, l.made, l.paid, l.bonus, l.cost, l.percent, l.gross, l.discount, l.net, l.units, l.unit_cost, l.reason, p.id
            FROM unnest(@ids, @medicines, @packs, @batches, @expiries, @mades, @paids, @bonuses, @costs, @percents, @grosses, @discounts, @nets, @units, @unitCosts, @reasons) WITH ORDINALITY
                AS l (id, medicine, pack, batch, expiry, made, paid, bonus, cost, percent, gross, discount, net, units, unit_cost, reason, no)
                LEFT JOIN procurement.purchase_order_lines p ON p.organization_id = @o AND p.purchase_order_id = @order AND p.medicine_id = l.medicine
            """, ("o", actor.OrganizationId), ("receipt", receiptId), ("order", orderId), ("ids", Column(_ => Guid.CreateVersion7())), ("medicines", Column(l => l.Input.MedicineId)), ("packs", Column(l => l.PackSize)),
            ("batches", Column(l => l.Input.BatchNumber)), ("expiries", Column(l => l.Input.ExpiryDate)), ("mades", Column(l => l.Input.ManufactureDate)), ("paids", Column(l => l.Input.PaidPacks)),
            ("bonuses", Column(l => l.Input.BonusPacks)), ("costs", Column(l => l.Input.UnitCostPerPack)), ("percents", Column(l => l.Input.DiscountPercent)), ("grosses", Column(l => l.Amounts.Gross)),
            ("discounts", Column(l => l.Amounts.Discount)), ("nets", Column(l => l.Amounts.Net)), ("units", Column(l => l.Amounts.BaseUnits)), ("unitCosts", Column(l => l.Amounts.UnitCost)),
            ("reasons", Column(l => l.Input.ShelfLifeOverrideReason)));
    }
}
