using System.Text.RegularExpressions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

public sealed record TaxCategoryInput(string? Code, string? NameEn, string? NameAr, decimal? RatePercent, bool RequiresReview);

public sealed record TaxCategoryItem(Guid Id, string Code, string NameEn, string? NameAr, decimal RatePercent, bool RequiresReview, bool IsDefault, bool IsActive, string Etag);

/// <summary>Tax categories and the default one (US-03-03). Every change is audited; sales keep the rate they were made with.</summary>
public sealed partial class TaxCategoryService(Db db)
{
    [GeneratedRegex("^[A-Z0-9_]{2,20}$")]
    private static partial Regex CodePattern();

    public async Task<IReadOnlyList<TaxCategoryItem>> ListAsync(Actor actor, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await LoadAsync(s, actor);
    }

    public async Task<Result<TaxCategoryItem>> GetAsync(Actor actor, Guid id, CancellationToken ct)
        => (await ListAsync(actor, ct)).FirstOrDefault(c => c.Id == id) is { } item
            ? Result<TaxCategoryItem>.Success(item)
            : Result<TaxCategoryItem>.Failure(CatalogErrors.ReferenceNotFound);

    public Task<Result<TaxCategoryItem>> CreateAsync(Actor actor, TaxCategoryInput input, CancellationToken ct)
        => Validate(input) is { } invalid
            ? Task.FromResult(Result<TaxCategoryItem>.Failure(invalid))
            : db.WriteAsync(async s =>
            {
                var id = Guid.CreateVersion7();
                await s.ExecuteAsync("""
                    INSERT INTO catalog.tax_categories (id, organization_id, code, name_en, name_ar, rate_percent, requires_review, created_by)
                    VALUES (@id, @o, @code, @en, @ar, @rate, @review, @u)
                    """, Parameters(actor, id, input));
                return await AuditedAsync(s, actor, id, "CATALOG.TAX_CATEGORY_CREATED", before: null);
            }, ct);

    public Task<Result<TaxCategoryItem>> UpdateAsync(Actor actor, Guid id, TaxCategoryInput input, string? ifMatch, CancellationToken ct)
        => Validate(input) is { } invalid
            ? Task.FromResult(Result<TaxCategoryItem>.Failure(invalid))
            : ChangeAsync(actor, id, "CATALOG.TAX_CATEGORY_UPDATED", current => ETags.Check(ifMatch, current.Etag), """
                UPDATE catalog.tax_categories SET code = @code, name_en = @en, name_ar = @ar, rate_percent = @rate, requires_review = @review, updated_at = now(), updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, Parameters(actor, id, input), ct);

    public Task<Result<TaxCategoryItem>> DeactivateAsync(Actor actor, Guid id, CancellationToken ct)
        => ChangeAsync(actor, id, "CATALOG.TAX_CATEGORY_DEACTIVATED", current => current.IsDefault ? CatalogErrors.TaxCategoryIsDefault : null,
            "UPDATE catalog.tax_categories SET is_active = false, updated_at = now(), updated_by = @u WHERE organization_id = @o AND id = @id",
            [("id", id), ("o", actor.OrganizationId), ("u", actor.UserId)], ct);

    public Task<Result<TaxCategoryItem>> SetDefaultAsync(Actor actor, Guid id, CancellationToken ct)
        => ChangeAsync(actor, id, "CATALOG.TAX_CATEGORY_SET_DEFAULT", current => current.IsActive ? null : CatalogErrors.ReferenceInactive, """
            UPDATE catalog.tax_categories SET is_default = false WHERE organization_id = @o AND is_default;
            UPDATE catalog.tax_categories SET is_default = true, updated_at = now(), updated_by = @u WHERE organization_id = @o AND id = @id;
            """, [("id", id), ("o", actor.OrganizationId), ("u", actor.UserId)], ct);

    private Task<Result<TaxCategoryItem>> ChangeAsync(Actor actor, Guid id, string auditAction, Func<TaxCategoryItem, Error?> check, string sql, (string, object?)[] parameters, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            // All rows are locked in one order: "one active default" is a rule about several of them.
            var before = (await LoadAsync(s, actor, " FOR UPDATE")).Find(c => c.Id == id);
            if ((before is null ? CatalogErrors.ReferenceNotFound : check(before)) is { } refused)
            {
                return Result<TaxCategoryItem>.Failure(refused);
            }

            await s.ExecuteAsync(sql, parameters);
            return await AuditedAsync(s, actor, id, auditAction, before);
        }, ct);

    private static async Task<Result<TaxCategoryItem>> AuditedAsync(DbSession s, Actor actor, Guid id, string action, TaxCategoryItem? before)
    {
        var after = (await LoadAsync(s, actor)).Single(c => c.Id == id);
        await s.AuditAsync(actor, action, "TaxCategory", id, before, after);
        return Result<TaxCategoryItem>.Success(after);
    }

    private static Error? Validate(TaxCategoryInput input)
    {
        var errors = new FieldErrors();
        errors.Text("nameEn", input.NameEn, 100, required: true);
        errors.Text("nameAr", input.NameAr, 100);
        errors.AddIf(!CodePattern().IsMatch(input.Code.Clean() ?? ""), "code", "CATALOG.CODE_INVALID");
        errors.AddIf(input.RatePercent is null, "ratePercent", "COMMON.REQUIRED");
        errors.AddIf(input.RatePercent is { } rate && (rate is < 0 or > 100 || decimal.Round(rate, 2) != rate), "ratePercent", "COMMON.OUT_OF_RANGE");
        return errors.ToError();
    }

    private static (string, object?)[] Parameters(Actor actor, Guid id, TaxCategoryInput input) =>
    [
        ("id", id), ("o", actor.OrganizationId), ("u", actor.UserId), ("code", input.Code.Clean()), ("en", input.NameEn.Clean()), ("ar", input.NameAr.Clean()),
        ("rate", input.RatePercent), ("review", input.RequiresReview),
    ];

    private static Task<List<TaxCategoryItem>> LoadAsync(DbSession s, Actor actor, string suffix = "")
        => s.QueryAsync("SELECT id, code, name_en, name_ar, rate_percent, requires_review, is_default, is_active, xmin::text AS etag FROM catalog.tax_categories WHERE organization_id = @o ORDER BY code" + suffix,
            r => new TaxCategoryItem(r.Get<Guid>("id"), r.Get<string>("code")!, r.Get<string>("name_en")!, r.Get<string>("name_ar"), r.Get<decimal>("rate_percent"),
                r.Get<bool>("requires_review"), r.Get<bool>("is_default"), r.Get<bool>("is_active"), r.ETag()),
            ("o", actor.OrganizationId));
}
