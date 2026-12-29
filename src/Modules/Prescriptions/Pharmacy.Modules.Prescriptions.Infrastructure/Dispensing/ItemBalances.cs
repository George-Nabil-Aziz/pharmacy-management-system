using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

/// <summary>Reads and writes what was dispensed of the items in their present fill. The caller holds the lock of the prescription when it writes.</summary>
internal static class ItemBalances
{
    /// <summary>The balance of each item that has a medicine.</summary>
    public static async Task<IReadOnlyDictionary<Guid, ItemBalance>> ReadAsync(DbSession s, Guid organizationId, IReadOnlyCollection<Guid> itemIds)
    {
        (string, object?)[] key = [("o", organizationId), ("ids", itemIds.ToArray())];
        var substitutions = (await s.QueryAsync("""
            SELECT u.prescription_item_id, u.id, u.substitute_medicine_id, u.item_quantity_base_units, u.substitute_quantity_base_units, u.dispensed_quantity_base_units, u.is_active
            FROM prescriptions.prescription_item_substitutions u JOIN prescriptions.prescriptions p ON p.organization_id = u.organization_id AND p.id = u.prescription_id AND p.refills_used = u.fill_number
            WHERE u.organization_id = @o AND u.prescription_item_id = ANY(@ids) ORDER BY u.id
            """, r => (Item: r.GetGuid(0), Balance: new SubstitutionBalance(r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetBoolean(6))), key)).ToLookup(u => u.Item, u => u.Balance);
        return (await s.QueryAsync("""
            SELECT id, prescribed_quantity_base_units, dispensed_quantity_base_units FROM prescriptions.prescription_items
            WHERE organization_id = @o AND id = ANY(@ids) AND medicine_id IS NOT NULL
            """, r => (Id: r.GetGuid(0), Prescribed: r.GetInt32(1), Dispensed: r.GetInt32(2)), key)).ToDictionary(i => i.Id, i =>
        {
            IReadOnlyList<SubstitutionBalance> own = [.. substitutions[i.Id]];
            return new ItemBalance(i.Prescribed, i.Dispensed - own.Sum(u => u.Counted), own);
        });
    }

    /// <summary>
    /// Counts the dispensing records again after some were added or a substitution ended. Substitutions count the fill they were made in,
    /// items the present one, so a void of an earlier fill changes no item. Whole packs count completely. The excess of the item is what its
    /// packs held above the rest when they were given, substitutes included; only the constraint against dispensing too much reads it.
    /// </summary>
    public static async Task CountAsync(DbSession s, Guid organizationId, IReadOnlyCollection<Guid> itemIds, DateTimeOffset now)
    {
        await CountAsync(s, organizationId, itemIds);
        Guid[] settled = [.. (await ReadAsync(s, organizationId, itemIds)).Where(b => b.Value.Settled() != b.Value).Select(b => b.Key)];
        foreach (var itemId in settled)
        {
            await EndAsync(s, organizationId, "prescription_item_id", itemId, now);
        }

        if (settled.Length > 0)
        {
            await CountAsync(s, organizationId, settled); // an ended substitution counts its begun unit
        }
    }

    private static async Task CountAsync(DbSession s, Guid organizationId, IReadOnlyCollection<Guid> itemIds)
    {
        (string, object?)[] key = [("o", organizationId), ("ids", itemIds.ToArray())];
        await s.ExecuteAsync("""
            UPDATE prescriptions.prescription_item_substitutions u SET dispensed_quantity_base_units = d.quantity
            FROM (SELECT substitution_id, sum(quantity_base_units)::integer AS quantity FROM prescriptions.dispensing_records
                  WHERE organization_id = @o AND prescription_item_id = ANY(@ids) AND substitution_id IS NOT NULL GROUP BY substitution_id) d
            WHERE u.organization_id = @o AND u.id = d.substitution_id AND u.dispensed_quantity_base_units <> d.quantity
            """, key);
        await s.ExecuteAsync("""
            UPDATE prescriptions.prescription_items i
            SET dispensed_quantity_base_units = COALESCE((SELECT sum(r.quantity_base_units) FROM prescriptions.dispensing_records r
                    WHERE r.organization_id = @o AND r.prescription_item_id = i.id AND r.fill_number = p.refills_used AND r.substitution_id IS NULL), 0)
                + COALESCE((SELECT sum(u.counted_quantity_base_units) FROM prescriptions.prescription_item_substitutions u
                    WHERE u.organization_id = @o AND u.prescription_item_id = i.id AND u.fill_number = p.refills_used), 0),
                rounding_excess_base_units = COALESCE((SELECT sum(r.rounding_excess_base_units) FROM prescriptions.dispensing_records r
                    WHERE r.organization_id = @o AND r.prescription_item_id = i.id AND r.fill_number = p.refills_used AND r.substitution_id IS NULL), 0)
                + COALESCE((SELECT sum(GREATEST(0, u.counted_quantity_base_units
                        - (n.quantity * u.item_quantity_base_units + CASE WHEN u.is_active THEN 0 ELSE u.substitute_quantity_base_units - 1 END) / u.substitute_quantity_base_units))
                    FROM prescriptions.prescription_item_substitutions u CROSS JOIN LATERAL (
                        SELECT COALESCE(sum(r.quantity_base_units - r.rounding_excess_base_units), 0) AS quantity
                        FROM prescriptions.dispensing_records r WHERE r.organization_id = @o AND r.prescription_item_id = i.id AND r.substitution_id = u.id) n
                    WHERE u.organization_id = @o AND u.prescription_item_id = i.id AND u.fill_number = p.refills_used), 0)
            FROM prescriptions.prescriptions p WHERE i.organization_id = @o AND i.id = ANY(@ids) AND p.organization_id = @o AND p.id = i.prescription_id
            """, key);
    }

    /// <summary>Ends active substitutions; <paramref name="which"/> is constant SQL on <c>@id</c>.</summary>
    public static Task<int> EndAsync(DbSession s, Guid organizationId, string which, Guid id, DateTimeOffset now)
        => s.ExecuteAsync($"UPDATE prescriptions.prescription_item_substitutions SET is_active = false, ended_at = @now WHERE organization_id = @o AND is_active AND {which} = @id", ("now", now), ("o", organizationId), ("id", id));
}
