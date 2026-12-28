using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

public sealed record DocumentFilter(string? Status, int? Page, int? PageSize);

/// <summary>Stores and reads stock documents. The services decide what may be done with them.</summary>
public sealed class StockDocuments(Db db, ICatalogQueries catalog)
{
    public async Task<Result<Page<StockDocumentView>>> ListAsync(Actor actor, Guid branchId, string type, DocumentFilter filter, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.AddIf(filter.Status is not null && !DocumentStatus.All.Contains(filter.Status), "status", "COMMON.INVALID_ENUM");
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.ToError() ?? paging.Error) is { } invalid)
        {
            return Result<Page<StockDocumentView>>.Failure(invalid);
        }

        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("type", type), ("status", filter.Status), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset)];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_documents WHERE organization_id = @o AND branch_id = @b AND type = @type AND (@status::text IS NULL OR status = @status)", parameters);
        var items = await s.QueryAsync(StockDocumentView.Select + " AND (@status::text IS NULL OR d.status = @status) ORDER BY d.created_at DESC, d.id DESC LIMIT @limit OFFSET @offset",
            r => StockDocumentView.Map(r, actor.Can(BatchQueries.CostPermission)), parameters);
        return Result<Page<StockDocumentView>>.Success(new Page<StockDocumentView>(items, paging.Value.Number, paging.Value.Size, total));
    }

    /// <summary>One document with its lines.</summary>
    public async Task<Result<StockDocumentView>> GetAsync(Actor actor, Guid branchId, string type, Guid id, CancellationToken ct)
    {
        StockDocumentView? document;
        List<DocumentLine> lines;
        await using (var s = await db.OpenAsync(ct))
        {
            document = await FindAsync(s, actor, branchId, type, id);
            lines = document is null ? [] : await LinesAsync(s, actor.OrganizationId, id);
        }

        if (document is null)
        {
            return Result<StockDocumentView>.Failure(InventoryErrors.NotFound);
        }

        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. lines.Select(l => l.MedicineId).Distinct()], null, ct);
        return Result<StockDocumentView>.Success(document with
        {
            Lines = [.. lines.Select(l => new StockDocumentLineView(l.Id, MedicineName.Of(medicines[l.MedicineId]), l.Direction, l.BatchId, l.BatchNumber!, l.ExpiryDate!.Value,
                actor.Can(BatchQueries.CostPermission) ? l.UnitCost : null, l.SellingPriceOverride, l.Quantity, l.ReasonCode, l.Note))],
        });
    }

    /// <summary>
    /// Removes a draft and its lines (BR-04-033). It locks the row like submitting and posting do, so only one of them can succeed.
    /// Closed opening balances do not prevent it: nothing enters stock.
    /// </summary>
    public Task<Result> DiscardAsync(Actor actor, Guid branchId, string type, Guid id, string? ifMatch, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var document = await FindAsync(s, actor, branchId, type, id, forUpdate: true);
            var refused = document is null ? InventoryErrors.NotFound
                : ifMatch is null ? Errors.PreconditionRequired
                : document.Status != DocumentStatus.Draft || document.Number is not null ? InventoryErrors.InvalidTransition(document.Status)
                : ifMatch != document.Etag ? Errors.Concurrency : null;
            if (refused is not null)
            {
                return Result.Failure(refused);
            }

            await s.ExecuteAsync("""
                DELETE FROM inventory.stock_document_lines WHERE organization_id = @o AND document_id = @id;
                DELETE FROM inventory.stock_documents WHERE organization_id = @o AND id = @id;
                """, ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "INVENTORY.DOCUMENT_DRAFT_DISCARDED", type, id,
                before: new { document!.WriteOffType, document.Note, document.LineCount, document.CreatedAt, document.CreatedBy }, branchId: branchId);
            return Result.Success();
        }, ct);

    /// <summary>The document, or null. <paramref name="forUpdate"/> locks it until the transaction ends.</summary>
    internal static async Task<StockDocumentView?> FindAsync(DbSession s, Actor actor, Guid branchId, string type, Guid id, bool forUpdate = false)
    {
        if (forUpdate)
        {
            // Read after the lock was granted, so a waiting request sees the committed change.
            await s.ExecuteAsync("SELECT 1 FROM inventory.stock_documents WHERE organization_id = @o AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("id", id));
        }

        return await s.FirstAsync(StockDocumentView.Select + " AND d.id = @id", r => StockDocumentView.Map(r, actor.Can(BatchQueries.CostPermission)),
            ("o", actor.OrganizationId), ("b", branchId), ("type", type), ("id", id));
    }

    /// <summary>The lines. A line of an existing batch shows the number, expiry date and cost of that batch.</summary>
    internal static Task<List<DocumentLine>> LinesAsync(DbSession s, Guid organizationId, Guid documentId)
        => s.QueryAsync("""
            SELECT l.id, l.medicine_id, l.direction, l.batch_id, COALESCE(l.batch_number, b.batch_number) AS batch_number, COALESCE(l.expiry_date, b.expiry_date) AS expiry_date,
                COALESCE(b.unit_cost, l.unit_cost) AS unit_cost, l.selling_price_override, l.pack_size, l.quantity, l.reason_code, l.note
            FROM inventory.stock_document_lines l LEFT JOIN inventory.batches b ON b.id = l.batch_id
            WHERE l.organization_id = @o AND l.document_id = @d ORDER BY l.line_no
            """, r => new DocumentLine
        {
            Id = r.Get<Guid>("id"),
            MedicineId = r.Get<Guid>("medicine_id"),
            Direction = r.Get<string>("direction")!,
            BatchId = r.Get<Guid?>("batch_id"),
            BatchNumber = r.Get<string>("batch_number"),
            ExpiryDate = r.Get<DateOnly?>("expiry_date"),
            UnitCost = r.Get<decimal?>("unit_cost"),
            SellingPriceOverride = r.Get<decimal?>("selling_price_override"),
            PackSize = r.Get<int>("pack_size"),
            Quantity = r.Get<int>("quantity"),
            ReasonCode = r.Get<string>("reason_code"),
            Note = r.Get<string>("note"),
        }, ("o", organizationId), ("d", documentId));

    /// <summary>Creates a draft, or replaces the content of an existing one when <paramref name="id"/> is given.</summary>
    /// <param name="check">May refuse the lines after it read the draft as it was. The version is checked before, and the draft is locked.</param>
    internal async Task<Result<StockDocumentView>> SaveDraftAsync(Actor actor, Guid branchId, string type, Guid? id, string? ifMatch, string? note, string? writeOffType, IReadOnlyList<DocumentLine> lines, StockContext context, CancellationToken ct,
        Func<DbSession, Task<Error?>>? check = null)
        => await db.TransactAsync(async s =>
        {
            var documentId = id ?? Guid.CreateVersion7();
            if (id is null)
            {
                if (check is not null && await check(s) is { } invalid)
                {
                    return Result<StockDocumentView>.Failure(invalid);
                }

                await s.ExecuteAsync("INSERT INTO inventory.stock_documents (id, organization_id, branch_id, type, write_off_type, note, created_at, created_by) VALUES (@id, @o, @b, @type, @writeOff, @note, @at, @u)",
                    ("id", documentId), ("o", actor.OrganizationId), ("b", branchId), ("type", type), ("writeOff", writeOffType), ("note", note), ("at", context.At.UtcDateTime), ("u", actor.UserId));
            }
            else
            {
                var current = await FindAsync(s, actor, branchId, type, documentId, forUpdate: true);
                var refused = current is null ? InventoryErrors.NotFound
                    : ifMatch is null ? Errors.PreconditionRequired
                    : ifMatch != current.Etag ? Errors.Concurrency
                    : current.Status != DocumentStatus.Draft ? InventoryErrors.InvalidTransition(current.Status)
                    : check is null ? null : await check(s);
                if (refused is not null)
                {
                    return Result<StockDocumentView>.Failure(refused);
                }

                await s.ExecuteAsync("""
                    UPDATE inventory.stock_documents SET note = @note, write_off_type = @writeOff,
                        edited_by = CASE WHEN @u = ANY(edited_by) THEN edited_by ELSE edited_by || @u END WHERE organization_id = @o AND id = @id;
                    DELETE FROM inventory.stock_document_lines WHERE organization_id = @o AND document_id = @id;
                    """, ("note", note), ("writeOff", writeOffType), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", documentId));
            }

            await s.ExecuteAsync("""
                INSERT INTO inventory.stock_document_lines (id, organization_id, document_id, line_no, medicine_id, direction, batch_id, batch_number, expiry_date, unit_cost, selling_price_override, pack_size, quantity, reason_code, note)
                SELECT l.id, @o, @d, l.no, l.medicine, l.direction, l.batch, l.number, l.expiry, l.cost, l.price, l.pack_size, l.quantity, l.reason, l.note
                FROM unnest(@ids, @medicines, @directions, @batches, @numbers, @expiries, @costs, @prices, @packSizes, @quantities, @reasons, @notes) WITH ORDINALITY
                    AS l (id, medicine, direction, batch, number, expiry, cost, price, pack_size, quantity, reason, note, no)
                """, ("o", actor.OrganizationId), ("d", documentId), ("ids", lines.Select(l => l.Id).ToArray()), ("medicines", lines.Select(l => l.MedicineId).ToArray()),
                ("directions", lines.Select(l => l.Direction).ToArray()), ("batches", lines.Select(l => l.BatchId).ToArray()), ("numbers", lines.Select(l => l.BatchNumber).ToArray()),
                ("expiries", lines.Select(l => l.ExpiryDate).ToArray()), ("costs", lines.Select(l => l.UnitCost).ToArray()), ("prices", lines.Select(l => l.SellingPriceOverride).ToArray()),
                ("packSizes", lines.Select(l => l.PackSize).ToArray()), ("quantities", lines.Select(l => l.Quantity).ToArray()), ("reasons", lines.Select(l => l.ReasonCode).ToArray()), ("notes", lines.Select(l => l.Note).ToArray()));
            return Result<StockDocumentView>.Success((await FindAsync(s, actor, branchId, type, documentId))!);
        }, ct);
}
