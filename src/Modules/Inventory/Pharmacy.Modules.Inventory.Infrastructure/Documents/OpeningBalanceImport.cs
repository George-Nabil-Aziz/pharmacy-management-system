using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

public sealed record OpeningBalanceImported(StockDocumentView Document, int RowsRead, int LinesCreated, int Merged);

/// <summary>Turns a CSV file of shelf stock into a draft opening balance (US-04-10).</summary>
public sealed class OpeningBalanceImport(Db db, StockDocuments documents, StockContexts contexts, ICatalogQueries catalog)
{
    private const string Medicine = "medicineCode"; // code or barcode
    private static readonly string[] Required = [Medicine, "batchNumber", "expiry", "unitCost", "quantity"];
    private static readonly string[] Optional = ["unit", "sellingPriceOverride"];

    public async Task<Result<OpeningBalanceImported>> ImportAsync(Actor actor, Guid branchId, HttpRequest request, CancellationToken ct)
    {
        await using (var s = await db.OpenAsync(ct))
        {
            if (await OpeningBalanceService.IsLockedAsync(s, actor.OrganizationId, branchId))
            {
                return Result<OpeningBalanceImported>.Failure(InventoryErrors.OpeningBalanceLocked);
            }
        }

        var read = await CsvImport.ReadAsync(request, Required, Optional, ct);
        if (!read.IsSuccess)
        {
            return Result<OpeningBalanceImported>.Failure(read.Error!);
        }

        var (file, context) = (read.Value!, await contexts.CreateAsync(actor, branchId, ct));
        var ids = await catalog.FindByCodesAsync(actor.OrganizationId, [.. Enumerable.Range(0, file.Rows.Count).Select(row => file.Text(row, Medicine)).Distinct()], ct);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. ids.Values.Distinct()], null, ct);
        var lines = new List<DocumentLine>(file.Rows.Count);
        for (var row = 0; row < file.Rows.Count; row++)
        {
            lines.Add(ReadLine(file, row, context, ids.TryGetValue(file.Text(row, Medicine), out var id) ? medicines[id] : null));
            file.AddIf(lines[row].SellingPriceOverride is not null && !actor.Can(BatchCorrection.PricePermission), row, "sellingPriceOverride", InventoryErrors.PriceNotPermitted.Code);
        }

        // Only complete rows can be compared with each other and with the batches in stock.
        if (file.ToError() is null)
        {
            await using var s = await db.OpenAsync(ct);
            foreach (var (line, field, code) in await OpeningBalanceService.FindConflictsAsync(s, context, lines))
            {
                file.AddIf(true, line, field == "expiryDate" ? "expiry" : field, code);
            }
        }

        if (file.ToError() is { } invalid)
        {
            return Result<OpeningBalanceImported>.Failure(invalid);
        }

        var merged = OpeningBalanceService.Merge(lines);
        var saved = await documents.SaveDraftAsync(actor, branchId, DocumentType.OpeningBalance, null, null, null, null, merged, context, ct);
        return saved.IsSuccess
            ? Result<OpeningBalanceImported>.Success(new OpeningBalanceImported(saved.Value!, lines.Count, merged.Count, lines.Count - merged.Count))
            : Result<OpeningBalanceImported>.Failure(saved.Error!);
    }

    private static DocumentLine ReadLine(CsvImport file, int row, StockContext context, CatalogMedicine? medicine)
    {
        var (unit, priceText) = (file.Text(row, "unit").ToUpperInvariant(), file.Text(row, "sellingPriceOverride"));
        var (count, price) = (file.Whole(row, "quantity"), file.Number(row, "sellingPriceOverride"));
        file.AddIf(unit is not ("" or "BASE" or "PACK"), row, "unit", "COMMON.INVALID_ENUM");
        file.AddIf(priceText.Length > 0 && price is null, row, "sellingPriceOverride", "INVENTORY.SELLING_PRICE_INVALID");
        var quantity = count is null ? null : unit == "PACK" ? PackQuantity.ToBaseUnits(count, null, medicine?.PackSize ?? 1) : PackQuantity.ToBaseUnits(null, count, 1);
        file.AddIf(quantity is null, row, "quantity", "INVENTORY.INVALID_QUANTITY");

        var errors = new FieldErrors();
        var line = OpeningBalanceService.Line(errors, "", context, medicine?.Id ?? Guid.Empty, medicine, file.Text(row, "batchNumber"), BatchFormat.ParseExpiry(file.Text(row, "expiry")), file.Number(row, "unitCost"), quantity ?? 1, price);
        foreach (var (field, code) in errors.All)
        {
            file.AddIf(true, row, field switch { "medicineId" => Medicine, "expiryDate" => "expiry", _ => field }, code);
        }

        return line;
    }
}
