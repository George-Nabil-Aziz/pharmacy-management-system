using System.Globalization;
using System.Text;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stock;

/// <param name="From">First business date.</param>
/// <param name="To">Last business date.</param>
/// <param name="NewestFirst">Default: oldest first, so that the balances can be read from top to bottom.</param>
public sealed record MovementFilter(Guid? BatchId, string? Type, DateOnly? From, DateOnly? To, bool? NewestFirst, string? Cursor, int? Limit);

/// <summary>Movements of a medicine or of the whole branch, with the running balance of each batch (US-04-08).</summary>
public sealed class StockCard(Db db, ICatalogQueries catalog, DocumentNumbers numbers)
{
    private const int MaxLimit = 200;
    private const int MaxExportRows = 100_000;

    private const string Where = """
         AND (@medicine::uuid IS NULL OR m.medicine_id = @medicine)
         AND (@batch::uuid IS NULL OR m.batch_id = @batch)
         AND (@type::text IS NULL OR m.type = @type)
         AND (@from::date IS NULL OR m.business_date >= @from)
         AND (@to::date IS NULL OR m.business_date <= @to)
        """;

    /// <param name="medicineId">Null for the ledger of the branch.</param>
    public async Task<Result<CursorPage<MovementView>>> ListAsync(Actor actor, Guid branchId, Guid? medicineId, MovementFilter filter, CancellationToken ct)
    {
        var errors = Check(filter);
        errors.AddIf(filter.Limit is < 1 or > MaxLimit, "limit", "COMMON.OUT_OF_RANGE");
        long cursor = 0;
        errors.AddIf(!string.IsNullOrEmpty(filter.Cursor) && !long.TryParse(filter.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out cursor), "cursor", "COMMON.CURSOR_INVALID");
        if ((errors.ToError() ?? await CheckMedicineAsync(actor, medicineId, ct)) is { } refused)
        {
            return Result<CursorPage<MovementView>>.Failure(refused);
        }

        var limit = filter.Limit ?? 50;
        var newestFirst = filter.NewestFirst ?? false;
        var rows = await ReadAsync(actor, branchId, medicineId, filter,
            newestFirst ? " AND (@cursor = 0 OR m.position < @cursor) ORDER BY m.position DESC" : " AND m.position > @cursor ORDER BY m.position", cursor, limit + 1, ct);
        return Result<CursorPage<MovementView>>.Success(rows.Count <= limit
            ? new CursorPage<MovementView>(rows, null)
            : new CursorPage<MovementView>([.. rows.Take(limit)], rows[limit - 1].Position.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>The whole card as a CSV file with a byte order mark, so that Excel reads the Arabic text.</summary>
    public async Task<Result<byte[]>> ExportAsync(Actor actor, Guid branchId, Guid medicineId, MovementFilter filter, bool arabic, CancellationToken ct)
    {
        if (!actor.Can("reports.export"))
        {
            return Result<byte[]>.Failure(new Error("IDENTITY.PERMISSION_DENIED", "You do not have permission to export.", ErrorKind.Forbidden));
        }

        if ((Check(filter).ToError() ?? await CheckMedicineAsync(actor, medicineId, ct)) is { } refused)
        {
            return Result<byte[]>.Failure(refused);
        }

        var rows = await ReadAsync(actor, branchId, medicineId, filter, " ORDER BY m.position", 0, MaxExportRows + 1, ct);
        if (rows.Count > MaxExportRows)
        {
            return Result<byte[]>.Failure(InventoryErrors.ExportTooLarge);
        }

        var withCosts = actor.Can(BatchQueries.CostPermission);
        string[] header = arabic
            ? ["رقم التشغيلة", "التسلسل", "تاريخ العمل", "الوقت (UTC)", "النوع", "الكمية", "الرصيد بعد الحركة", "نوع المستند", "رقم المستند", "معرف المستند", "تكلفة الوحدة"]
            : ["Batch", "Sequence", "Business date", "Time (UTC)", "Type", "Quantity", "Balance after", "Document type", "Document number", "Document id", "Unit cost"];
        var csv = new StringBuilder(Csv.Line([.. withCosts ? header : header[..^1]]));
        foreach (var m in rows)
        {
            object?[] fields = [m.BatchNumber, m.BatchSequence, m.BusinessDate, m.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), m.Type, m.QuantityDelta, m.BalanceAfter,
                m.SourceDocumentType, m.SourceDocumentNumber, m.SourceDocumentId, m.UnitCost];
            csv.Append(Csv.Line(withCosts ? fields : fields[..^1]));
        }

        return Result<byte[]>.Success([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())]);
    }

    private static FieldErrors Check(MovementFilter filter)
    {
        var errors = new FieldErrors();
        errors.AddIf(filter.Type is not null && MovementType.All.All(t => t.Code != filter.Type), "type", "COMMON.INVALID_ENUM");
        errors.AddIf(filter.From > filter.To, "from", "COMMON.OUT_OF_RANGE");
        return errors;
    }

    private async Task<Error?> CheckMedicineAsync(Actor actor, Guid? medicineId, CancellationToken ct)
        => medicineId is null || (await catalog.GetMedicinesAsync(actor.OrganizationId, null, [medicineId.Value], null, ct)).Count == 1 ? null : InventoryErrors.NotFound;

    private async Task<List<MovementView>> ReadAsync(Actor actor, Guid branchId, Guid? medicineId, MovementFilter filter, string order, long cursor, int limit, CancellationToken ct)
    {
        List<MovementView> movements;
        await using (var s = await db.OpenAsync(ct))
        {
            movements = await s.QueryAsync(MovementView.Select + Where + order + " LIMIT @limit", r => MovementView.Map(r, actor.Can(BatchQueries.CostPermission)),
                ("o", actor.OrganizationId), ("b", branchId), ("medicine", medicineId), ("batch", filter.BatchId), ("type", filter.Type), ("from", filter.From), ("to", filter.To), ("cursor", cursor), ("limit", limit));
        }

        return await numbers.AddAsync(actor.OrganizationId, movements, ct);
    }
}
