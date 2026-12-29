using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <param name="Bidirectional">Also link the other way round. True when it is missing.</param>
public sealed record AlternativeInput(Guid? AlternativeMedicineId, bool? Bidirectional, string? Note);

/// <param name="IsMutual">The other medicine has this one as an alternative too.</param>
public sealed record Alternative(MedicineListItem Medicine, string? Note, bool IsMutual);

/// <param name="Disclaimer">Goes with every answer: the system makes no therapeutic claim (BR-03-017).</param>
public sealed record AlternativeList(IReadOnlyList<Alternative> Items, string Disclaimer);

public sealed record SuggestionList(IReadOnlyList<MedicineListItem> Items, string Disclaimer);

/// <summary>Linked alternatives of a medicine, and suggestions with the same composition (US-03-13).</summary>
public sealed class MedicineAlternatives(Db db, TimeProvider clock) : IMedicineAlternatives
{
    public const int MaxPerMedicine = 20;
    public const string Disclaimer = "Decision support for a pharmacist. No claim of therapeutic equivalence or interchangeability.";

    /// <summary>Inactive ones too, with their status, so that they can be unlinked.</summary>
    /// <param name="branchId">Whose prices to show.</param>
    public async Task<Result<AlternativeList>> ListAsync(Actor actor, Guid medicineId, Guid? branchId, CancellationToken ct)
        => await ReadAsync(actor, medicineId, branchId, async s => new AlternativeList(await s.QueryAsync($"""
            SELECT {MedicineListItem.Columns}, a.note, EXISTS (SELECT 1 FROM catalog.medicine_alternatives r
                WHERE r.organization_id = @o AND r.medicine_id = a.alternative_medicine_id AND r.alternative_medicine_id = a.medicine_id) AS mutual
            FROM catalog.medicine_alternatives a JOIN catalog.medicines m ON m.organization_id = a.organization_id AND m.id = a.alternative_medicine_id
            {MedicineListItem.Joins}
            WHERE a.organization_id = @o AND a.medicine_id = @id ORDER BY m.normalized_name_en, m.id
            """, r => new Alternative(MedicineListItem.Map(r), r.Get<string>("note"), r.Get<bool>("mutual")), ("o", actor.OrganizationId), ("id", medicineId), ("b", branchId)), Disclaimer), ct);

    /// <summary>
    /// Active medicines of the same dosage form with exactly the same ingredients and strengths. A medicine without recorded
    /// ingredients has no suggestions, because nothing is known about it.
    /// </summary>
    public async Task<Result<SuggestionList>> SuggestAsync(Actor actor, Guid medicineId, Guid? branchId, CancellationToken ct)
        => await ReadAsync(actor, medicineId, branchId, async s => new SuggestionList(await s.QueryAsync($"""
            WITH mine AS (SELECT active_ingredient_id, strength_value, strength_unit FROM catalog.medicine_ingredients WHERE organization_id = @o AND medicine_id = @id)
            SELECT {MedicineListItem.Columns}
            FROM catalog.medicines m
            {MedicineListItem.Joins}
            WHERE m.organization_id = @o AND m.id <> @id AND m.status = 'Active'
              AND m.dosage_form_id = (SELECT dosage_form_id FROM catalog.medicines WHERE organization_id = @o AND id = @id)
              AND m.id IN (SELECT i.medicine_id FROM catalog.medicine_ingredients i WHERE i.organization_id = @o AND i.active_ingredient_id = (SELECT active_ingredient_id FROM mine LIMIT 1))
              AND (SELECT count(*) FROM catalog.medicine_ingredients i WHERE i.organization_id = @o AND i.medicine_id = m.id) = (SELECT count(*) FROM mine)
              AND NOT EXISTS (SELECT active_ingredient_id, strength_value, strength_unit FROM mine
                  EXCEPT SELECT i.active_ingredient_id, i.strength_value, i.strength_unit FROM catalog.medicine_ingredients i WHERE i.organization_id = @o AND i.medicine_id = m.id)
              AND NOT EXISTS (SELECT 1 FROM catalog.medicine_alternatives a WHERE a.organization_id = @o AND a.medicine_id = @id AND a.alternative_medicine_id = m.id)
            ORDER BY m.normalized_name_en, m.id LIMIT @limit
            """, MedicineListItem.Map, ("o", actor.OrganizationId), ("id", medicineId), ("b", branchId), ("limit", MaxPerMedicine)), Disclaimer), ct);

    public async Task<Result<AlternativeList>> LinkAsync(Actor actor, Guid medicineId, AlternativeInput input, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.AddIf(input.AlternativeMedicineId is null, "alternativeMedicineId", "COMMON.REQUIRED");
        errors.Text("note", input.Note, 200);
        if (errors.ToError() is { } invalid)
        {
            return Result<AlternativeList>.Failure(invalid);
        }

        var (other, both) = (input.AlternativeMedicineId!.Value, input.Bidirectional ?? true);
        if (other == medicineId)
        {
            return Result<AlternativeList>.Failure(CatalogErrors.AlternativeSelfReference);
        }

        var linked = await db.WriteAsync(async s =>
        {
            if (await LockAsync(s, actor, medicineId, other) is not { } active)
            {
                return Result<bool>.Failure(CatalogErrors.MedicineNotFound);
            }

            if (!active)
            {
                return Result<bool>.Failure(CatalogErrors.MedicineInactive);
            }

            var links = await s.QueryAsync("SELECT medicine_id, alternative_medicine_id FROM catalog.medicine_alternatives WHERE organization_id = @o AND medicine_id IN (@a, @b)",
                r => (From: r.GetGuid(0), To: r.GetGuid(1)), ("o", actor.OrganizationId), ("a", medicineId), ("b", other));
            if (links.Contains((medicineId, other)))
            {
                return Result<bool>.Failure(CatalogErrors.AlternativeDuplicate);
            }

            var wanted = new List<(Guid From, Guid To)> { (medicineId, other) };
            if (both && !links.Contains((other, medicineId)))
            {
                wanted.Add((other, medicineId));
            }

            if (wanted.Exists(w => links.Count(l => l.From == w.From) >= MaxPerMedicine))
            {
                return Result<bool>.Failure(CatalogErrors.AlternativeLimitExceeded);
            }

            foreach (var (from, to) in wanted)
            {
                await s.ExecuteAsync("INSERT INTO catalog.medicine_alternatives (organization_id, medicine_id, alternative_medicine_id, note, created_at, created_by) VALUES (@o, @from, @to, @note, @now, @u)",
                    ("o", actor.OrganizationId), ("from", from), ("to", to), ("note", input.Note.Clean()), ("now", clock.GetUtcNow()), ("u", actor.UserId));
            }

            await s.AuditAsync(actor, "CATALOG.ALTERNATIVE_LINKED", "Medicine", medicineId, after: new { alternativeMedicineId = other, bothWays = wanted.Count == 2, note = input.Note.Clean() });
            return Result<bool>.Success(true);
        }, ct);
        return linked.IsSuccess ? await ListAsync(actor, medicineId, null, ct) : Result<AlternativeList>.Failure(linked.Error!);
    }

    /// <summary>Also works for an inactive medicine.</summary>
    public async Task<Result> UnlinkAsync(Actor actor, Guid medicineId, Guid alternativeId, bool bothWays, CancellationToken ct)
        => await db.WriteAsync(async s =>
        {
            if (await LockAsync(s, actor, medicineId, alternativeId) is null
                || await s.ExecuteAsync("DELETE FROM catalog.medicine_alternatives WHERE organization_id = @o AND medicine_id = @a AND alternative_medicine_id = @b",
                    ("o", actor.OrganizationId), ("a", medicineId), ("b", alternativeId)) == 0)
            {
                return Result<bool>.Failure(CatalogErrors.MedicineNotFound);
            }

            var reverse = bothWays && await s.ExecuteAsync("DELETE FROM catalog.medicine_alternatives WHERE organization_id = @o AND medicine_id = @b AND alternative_medicine_id = @a",
                ("o", actor.OrganizationId), ("a", medicineId), ("b", alternativeId)) > 0;
            await s.AuditAsync(actor, "CATALOG.ALTERNATIVE_UNLINKED", "Medicine", medicineId, before: new { alternativeMedicineId = alternativeId, bothWays = reverse });
            return Result<bool>.Success(true);
        }, ct);

    public async Task<IReadOnlyList<Guid>?> FindActiveAsync(Guid organizationId, Guid medicineId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return !await ExistsAsync(s, organizationId, medicineId) ? null : await s.QueryAsync("""
            SELECT m.id FROM catalog.medicine_alternatives a JOIN catalog.medicines m ON m.organization_id = a.organization_id AND m.id = a.alternative_medicine_id
            WHERE a.organization_id = @o AND a.medicine_id = @id AND m.status = 'Active' ORDER BY m.normalized_name_en, m.id
            """, r => r.GetGuid(0), ("o", organizationId), ("id", medicineId));
    }

    private async Task<Result<T>> ReadAsync<T>(Actor actor, Guid medicineId, Guid? branchId, Func<DbSession, Task<T>> read, CancellationToken ct)
    {
        if (branchId is { } branch && BranchScope.Check(actor, branch) is { } refused)
        {
            return Result<T>.Failure(refused);
        }

        await using var s = await db.OpenAsync(ct);
        return await ExistsAsync(s, actor.OrganizationId, medicineId) ? Result<T>.Success(await read(s)) : Result<T>.Failure(CatalogErrors.MedicineNotFound);
    }

    private static Task<bool> ExistsAsync(DbSession s, Guid organizationId, Guid id)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM catalog.medicines WHERE organization_id = @o AND id = @id)", ("o", organizationId), ("id", id));

    /// <summary>
    /// Locks both medicines in the order of their ids, so that simultaneous links cannot pass the limit together. Null when one
    /// does not exist; otherwise whether both are active.
    /// </summary>
    private static async Task<bool?> LockAsync(DbSession s, Actor actor, Guid a, Guid b)
    {
        var statuses = await s.QueryAsync("SELECT status FROM catalog.medicines WHERE organization_id = @o AND id IN (@a, @b) ORDER BY id FOR NO KEY UPDATE",
            r => r.GetString(0), ("o", actor.OrganizationId), ("a", a), ("b", b));
        return statuses.Count < 2 ? null : statuses.TrueForAll(status => status == "Active");
    }
}
