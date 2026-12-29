using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

public sealed record ShelfLabelItem(Guid? MedicineId, int? Copies);

/// <param name="Template">Width and height in mm, one of <see cref="ShelfLabels.Templates"/>.</param>
public sealed record ShelfLabelRequest(string? Template, IReadOnlyList<ShelfLabelItem?>? Items);

/// <param name="PackPrice">What the branch sells the pack for.</param>
/// <param name="Barcode">The primary barcode; null when the medicine has none.</param>
public sealed record ShelfLabel(Guid MedicineId, int Copies, string TradeNameEn, string? TradeNameAr, string? StrengthText, LocalizedName DosageForm, decimal PackPrice, string? Barcode);

public sealed record ShelfLabelSheet(string Template, DateOnly PrintDate, IReadOnlyList<ShelfLabel> Labels);

/// <summary>
/// What is printed on shelf labels, after every check (US-03-18). The browser draws and prints them, because it can shape
/// Arabic text and prints receipts already.
/// </summary>
public sealed class ShelfLabels(Db db, TimeProvider clock)
{
    public const int MaxMedicines = 500;
    public const int MaxCopies = 100;
    public const int MaxLabels = 2000;

    public static IReadOnlyList<string> Templates { get; } = ["38x25", "50x30"];

    public async Task<Result<ShelfLabelSheet>> PrepareAsync(Actor actor, Guid branchId, ShelfLabelRequest request, CancellationToken ct)
    {
        var items = request.Items ?? [];
        var errors = new FieldErrors();
        errors.AddIf(string.IsNullOrEmpty(request.Template), "template", "COMMON.REQUIRED");
        errors.OneOf("template", request.Template, Templates);
        errors.AddIf(items.Count == 0, "items", "COMMON.REQUIRED");
        var seen = new HashSet<Guid>();
        foreach (var (i, item) in items.Index().Take(MaxMedicines))
        {
            errors.AddIf(item?.MedicineId is null, $"items[{i}].medicineId", "COMMON.REQUIRED");
            errors.AddIf(item?.MedicineId is { } id && !seen.Add(id), $"items[{i}].medicineId", "COMMON.DUPLICATE");
            errors.AddIf(item?.Copies is null, $"items[{i}].copies", "COMMON.REQUIRED");
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<ShelfLabelSheet>.Failure(invalid);
        }

        if (items.Count > MaxMedicines || items.Any(i => i!.Copies is < 1 or > MaxCopies) || items.Sum(i => i!.Copies!.Value) > MaxLabels)
        {
            return Result<ShelfLabelSheet>.Failure(CatalogErrors.LabelLimitExceeded);
        }

        await using var s = await db.OpenAsync(ct);
        var medicines = (await s.QueryAsync($"SELECT {MedicineListItem.Columns} FROM catalog.medicines m {MedicineListItem.Joins} WHERE m.organization_id = @o AND m.id = ANY(@ids)",
            MedicineListItem.Map, ("o", actor.OrganizationId), ("b", branchId), ("ids", seen.ToArray()))).ToDictionary(m => m.Id);
        if (medicines.Count < seen.Count)
        {
            return Result<ShelfLabelSheet>.Failure(CatalogErrors.MedicineNotFound);
        }

        if (medicines.Values.Where(m => m.Status != "Active").Select(m => m.Id).ToList() is { Count: > 0 } inactive)
        {
            return Result<ShelfLabelSheet>.Failure(CatalogErrors.MedicineInactive with { Extensions = new Dictionary<string, object?> { ["medicineIds"] = inactive } });
        }

        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        return Result<ShelfLabelSheet>.Success(new ShelfLabelSheet(request.Template!, today, [.. items.Select(i =>
        {
            var m = medicines[i!.MedicineId!.Value];
            return new ShelfLabel(m.Id, i.Copies!.Value, m.TradeNameEn, m.TradeNameAr, m.StrengthText, m.DosageForm, m.Price.PackPrice, m.PrimaryBarcode);
        })]));
    }
}
