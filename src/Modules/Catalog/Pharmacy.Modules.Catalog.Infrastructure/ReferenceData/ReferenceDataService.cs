using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

/// <summary>The simple reference lists: same rules, one extra column at most. All members are constants used to build SQL.</summary>
public sealed record ReferenceKind(string Route, string Table, int NameLength, string? ExtraColumn = null)
{
    public static readonly ReferenceKind Manufacturers = new("manufacturers", "catalog.manufacturers", 150, "country_code");
    public static readonly ReferenceKind ActiveIngredients = new("active-ingredients", "catalog.active_ingredients", 200);
    public static readonly ReferenceKind DosageForms = new("dosage-forms", "catalog.dosage_forms", 100, "code");

    public static IReadOnlyList<ReferenceKind> All { get; } = [Manufacturers, ActiveIngredients, DosageForms];
}

/// <param name="CountryCode">Manufacturers only.</param>
/// <param name="Code">Dosage forms only.</param>
public sealed record ReferenceInput(string? NameEn, string? NameAr, string? CountryCode, string? Code);

public sealed record ReferenceItem(
    Guid Id,
    string NameEn,
    string? NameAr,
    bool IsActive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CountryCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsSeeded,
    string Etag);

/// <summary>Manufacturers, active ingredients and dosage forms (US-03-01).</summary>
public sealed partial class ReferenceDataService(Db db)
{
    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex CountryCodePattern();

    [GeneratedRegex("^[A-Z_]{2,30}$")]
    private static partial Regex DosageFormCodePattern();

    public async Task<Page<ReferenceItem>> ListAsync(Actor actor, ReferenceKind kind, string? search, bool? isActive, Paging paging, CancellationToken ct)
    {
        const string where = """
             WHERE organization_id = @o AND (@active::boolean IS NULL OR is_active = @active)
               AND (normalized_name_en LIKE @q OR normalized_name_ar LIKE @q)
            """;
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("active", isActive), ("q", LikePattern.Contains(search)), ("limit", paging.Size), ("offset", paging.Offset)];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>($"SELECT count(*) FROM {kind.Table}" + where, parameters[..3]);
        var items = await s.QueryAsync(Select(kind) + where + " ORDER BY normalized_name_en, id LIMIT @limit OFFSET @offset", r => Map(kind, r), parameters);
        return new Page<ReferenceItem>(items, paging.Number, paging.Size, total);
    }

    public async Task<Result<ReferenceItem>> GetAsync(Actor actor, ReferenceKind kind, Guid id, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await FindAsync(s, actor, kind, id);
    }

    public Task<Result<ReferenceItem>> CreateAsync(Actor actor, ReferenceKind kind, ReferenceInput input, CancellationToken ct)
        => Validate(kind, input) is { } invalid
            ? Task.FromResult(Result<ReferenceItem>.Failure(invalid))
            : db.WriteAsync(async s =>
            {
                var id = Guid.CreateVersion7();
                var (column, value) = kind.ExtraColumn is null ? ("", "") : ($", {kind.ExtraColumn}", ", @extra");
                await s.ExecuteAsync($"""
                    INSERT INTO {kind.Table} (id, organization_id, name_en, name_ar, normalized_name_en, normalized_name_ar, created_by{column})
                    VALUES (@id, @o, @en, @ar, @nen, @nar, @u{value})
                    """, Parameters(actor, kind, id, input));
                return await FindAsync(s, actor, kind, id);
            }, ct);

    public Task<Result<ReferenceItem>> UpdateAsync(Actor actor, ReferenceKind kind, Guid id, ReferenceInput input, string? ifMatch, CancellationToken ct)
        => Validate(kind, input) is { } invalid
            ? Task.FromResult(Result<ReferenceItem>.Failure(invalid))
            : db.WriteAsync(async s =>
            {
                var current = await FindAsync(s, actor, kind, id, lockRow: true);
                if (current.Error is not null || ETags.Check(ifMatch, current.Value!.Etag) is not null)
                {
                    return Result<ReferenceItem>.Failure(current.Error ?? ETags.Check(ifMatch, current.Value!.Etag)!);
                }

                var extra = kind.ExtraColumn is null ? "" : $", {kind.ExtraColumn} = @extra";
                await s.ExecuteAsync($"""
                    UPDATE {kind.Table} SET name_en = @en, name_ar = @ar, normalized_name_en = @nen, normalized_name_ar = @nar{extra}, updated_at = now(), updated_by = @u
                    WHERE organization_id = @o AND id = @id
                    """, Parameters(actor, kind, id, input));
                if (kind == ReferenceKind.ActiveIngredients)
                {
                    // Medicines are found by ingredient name, so the new name is searchable at once (NFR-03-004).
                    var medicines = await s.QueryAsync("SELECT medicine_id FROM catalog.medicine_ingredients WHERE organization_id = @o AND active_ingredient_id = @id", r => r.GetGuid(0), ("o", actor.OrganizationId), ("id", id));
                    await MedicineWriter.RefreshSearchTextAsync(s, actor.OrganizationId, [.. medicines]);
                }

                return await FindAsync(s, actor, kind, id);
            }, ct);

    /// <summary>Reactivation is refused with NAME_DUPLICATE when an active item took the name in the meantime (unique index).</summary>
    public Task<Result<ReferenceItem>> SetActiveAsync(Actor actor, ReferenceKind kind, Guid id, bool active, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            await s.ExecuteAsync($"UPDATE {kind.Table} SET is_active = @a, updated_at = now(), updated_by = @u WHERE organization_id = @o AND id = @id AND is_active <> @a",
                ("a", active), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            return await FindAsync(s, actor, kind, id);
        }, ct);

    public Task<Result> DeleteAsync(Actor actor, ReferenceKind kind, Guid id, CancellationToken ct) => DeleteAsync(db, actor, kind.Table, id, ct);

    /// <summary>Deletes an unused item; a foreign key of a medicine (or child category) refuses it with 409.</summary>
    internal static async Task<Result> DeleteAsync(Db db, Actor actor, string table, Guid id, CancellationToken ct)
        => await db.WriteAsync(async s =>
            await s.ExecuteAsync($"DELETE FROM {table} WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", id)) == 1
                ? Result<bool>.Success(true)
                : Result<bool>.Failure(CatalogErrors.ReferenceNotFound), ct, CatalogErrors.ReferenceInUse);

    private static Error? Validate(ReferenceKind kind, ReferenceInput input)
    {
        var errors = new FieldErrors();
        errors.Names(input.NameEn, input.NameAr, kind.NameLength);
        if (kind == ReferenceKind.Manufacturers)
        {
            errors.AddIf(Extra(kind, input) is { } country && !CountryCodePattern().IsMatch(country), "countryCode", "CATALOG.COUNTRY_CODE_INVALID");
        }
        else if (kind == ReferenceKind.DosageForms)
        {
            errors.AddIf(!DosageFormCodePattern().IsMatch(Extra(kind, input) ?? ""), "code", "CATALOG.CODE_INVALID");
        }

        return errors.ToError();
    }

    private static string? Extra(ReferenceKind kind, ReferenceInput input)
        => kind == ReferenceKind.Manufacturers ? input.CountryCode.Clean()?.ToUpperInvariant() : input.Code.Clean();

    private static (string, object?)[] Parameters(Actor actor, ReferenceKind kind, Guid id, ReferenceInput input) =>
    [
        ("id", id), ("o", actor.OrganizationId), ("u", actor.UserId), ("en", input.NameEn.Clean()), ("ar", input.NameAr.Clean()),
        ("nen", input.NameEn.Normalized()), ("nar", input.NameAr.Normalized()), ("extra", Extra(kind, input)),
    ];

    private static string Select(ReferenceKind kind)
        => $"SELECT id, name_en, name_ar, is_active, {kind.ExtraColumn ?? "NULL::text"} AS extra, {(kind == ReferenceKind.DosageForms ? "is_seeded" : "NULL::boolean")} AS is_seeded, xmin::text AS etag FROM {kind.Table}";

    private static async Task<Result<ReferenceItem>> FindAsync(DbSession s, Actor actor, ReferenceKind kind, Guid id, bool lockRow = false)
    {
        var item = await s.FirstAsync(Select(kind) + " WHERE organization_id = @o AND id = @id" + (lockRow ? " FOR UPDATE" : ""), r => Map(kind, r), ("o", actor.OrganizationId), ("id", id));
        return item is null ? Result<ReferenceItem>.Failure(CatalogErrors.ReferenceNotFound) : Result<ReferenceItem>.Success(item);
    }

    private static ReferenceItem Map(ReferenceKind kind, NpgsqlDataReader r)
    {
        var extra = r.Get<string>("extra");
        return new ReferenceItem(r.Get<Guid>("id"), r.Get<string>("name_en")!, r.Get<string>("name_ar"), r.Get<bool>("is_active"),
            kind == ReferenceKind.Manufacturers ? extra : null, kind == ReferenceKind.DosageForms ? extra : null, r.Get<bool?>("is_seeded"), r.ETag());
    }
}

internal static class LikePattern
{
    /// <summary>Normalized text keeps only one LIKE wildcard, the percent sign.</summary>
    public static string Escape(string normalized) => normalized.Replace("%", "\\%", StringComparison.Ordinal);

    public static string Contains(string? text) => $"%{Escape(TextNormalizer.Normalize(text))}%";
}
