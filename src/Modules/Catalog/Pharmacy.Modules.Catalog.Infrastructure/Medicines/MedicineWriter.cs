using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Steps shared by the operations on a medicine. All of them run in the caller's transaction.</summary>
internal static class MedicineWriter
{
    /// <summary>
    /// Runs a change of one medicine: locks it, checks If-Match (unless <paramref name="requireMatch"/> is false), applies
    /// the change and returns the new state. Every change marks the medicine row, so its ETag changes too.
    /// </summary>
    public static Task<Result<MedicineDetail>> ChangeMedicineAsync(
        this Db db, Actor actor, Guid id, string? ifMatch, Func<DbSession, MedicineDetail, Task<Error?>> change, CancellationToken ct, bool requireMatch = true)
        => db.WriteAsync(async s =>
        {
            var current = await MedicineReader.FindAsync(s, actor, id, forUpdate: true);
            var error = current is null ? CatalogErrors.MedicineNotFound : requireMatch ? ETags.Check(ifMatch, current.Etag) : null;
            error ??= await change(s, current!);
            if (error is not null)
            {
                return Result<MedicineDetail>.Failure(error);
            }

            await s.ExecuteAsync("UPDATE catalog.medicines SET updated_at = now(), updated_by = @u WHERE organization_id = @o AND id = @id",
                ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            return Result<MedicineDetail>.Success((await MedicineReader.FindAsync(s, actor, id))!);
        }, ct);

    /// <summary>Rebuilds <c>search_text</c> from the stored normalized names. Parts are separated so a phrase never matches across two of them.</summary>
    public static Task RefreshSearchTextAsync(DbSession s, Guid organizationId, Guid[] medicineIds)
        => s.ExecuteAsync("""
            UPDATE catalog.medicines m SET search_text = ' ' || concat_ws(' | ', m.normalized_name_en, m.normalized_name_ar, m.normalized_generic_name,
                (SELECT string_agg(concat_ws(' | ', a.normalized_name_en, a.normalized_name_ar), ' | ' ORDER BY i.sort_order)
                 FROM catalog.medicine_ingredients i JOIN catalog.active_ingredients a ON a.id = i.active_ingredient_id
                 WHERE i.organization_id = m.organization_id AND i.medicine_id = m.id))
            WHERE m.organization_id = @o AND m.id = ANY(@ids)
            """, ("o", organizationId), ("ids", medicineIds));

    public static async Task ReplaceIngredientsAsync(DbSession s, Actor actor, Guid medicineId, IReadOnlyList<IngredientInput> rows)
    {
        await s.ExecuteAsync("DELETE FROM catalog.medicine_ingredients WHERE organization_id = @o AND medicine_id = @m", ("o", actor.OrganizationId), ("m", medicineId));
        rows = InOrder(rows);
        for (var i = 0; i < rows.Count; i++)
        {
            await s.ExecuteAsync("""
                INSERT INTO catalog.medicine_ingredients (organization_id, medicine_id, active_ingredient_id, strength_value, strength_unit, sort_order)
                VALUES (@o, @m, @a, @value, @unit, @sort)
                """, ("o", actor.OrganizationId), ("m", medicineId), ("a", rows[i].ActiveIngredientId), ("value", rows[i].StrengthValue), ("unit", rows[i].StrengthUnit), ("sort", i + 1));
        }
    }

    /// <summary>Display order. Rows with the same position keep the order of the request; stored as 1, 2, 3 they are read in the same order again.</summary>
    private static List<IngredientInput> InOrder(IReadOnlyList<IngredientInput> rows) => [.. rows.Select((r, i) => (Row: r, Order: r.SortOrder ?? i + 1)).OrderBy(x => x.Order).Select(x => x.Row)];

    /// <summary>Strengths in display order.</summary>
    public static IReadOnlyList<Strength> Strengths(IReadOnlyList<IngredientInput> rows)
        => [.. InOrder(rows).Select(r => new Strength(r.StrengthValue!.Value, r.StrengthUnit!))];

    public static IReadOnlyList<Strength> Strengths(MedicineDetail medicine) => [.. medicine.Ingredients.Select(i => new Strength(i.StrengthValue, i.StrengthUnit))];

    /// <summary>Records a price change in the append-only history and in the audit log. Null prices mean "no price".</summary>
    public static async Task RecordPriceChangeAsync(DbSession s, Actor actor, Guid medicineId, Guid? branchId, string changeType, PackPrice? before, PackPrice? after, string? reason)
    {
        await s.ExecuteAsync("""
            INSERT INTO catalog.medicine_price_history (id, organization_id, medicine_id, branch_id, change_type, old_pack_price, new_pack_price, old_base_unit_price, new_base_unit_price, reason, changed_by)
            VALUES (@id, @o, @m, @b, @type, @oldPack, @newPack, @oldUnit, @newUnit, @reason, @u)
            """, ("id", Guid.CreateVersion7()), ("o", actor.OrganizationId), ("m", medicineId), ("b", branchId), ("type", changeType), ("oldPack", before?.Pack), ("newPack", after?.Pack),
            ("oldUnit", before?.BaseUnit), ("newUnit", after?.BaseUnit), ("reason", reason), ("u", actor.UserId));
        if (changeType != "Initial") // the first price is part of the MEDICINE_CREATED entry
        {
            await s.AuditAsync(actor, "CATALOG.PRICE_CHANGED", "Medicine", medicineId, Snapshot(before), new { packPrice = after?.Pack, baseUnitPrice = after?.BaseUnit, reason }, branchId);
        }
    }

    private static object? Snapshot(PackPrice? price) => price is null ? null : new { packPrice = price.Pack, baseUnitPrice = price.BaseUnit };
}
