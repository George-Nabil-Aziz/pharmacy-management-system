using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

public sealed record CategoryInput(string? NameEn, string? NameAr, Guid? ParentId, int? SortOrder);

public sealed record CategoryItem(Guid Id, Guid? ParentId, string NameEn, string? NameAr, int Level, int SortOrder, bool IsActive, string Etag);

public sealed record CategoryNode(Guid Id, string NameEn, string? NameAr, int Level, int SortOrder, bool IsActive, string Etag, IReadOnlyList<CategoryNode> Children);

/// <summary>
/// Category tree with at most three levels (US-03-02). An organization has few categories, so every operation reads all
/// of them. Writes take one lock per organization: depth and cycles depend on several rows at once.
/// </summary>
public sealed class CategoryService(Db db)
{
    private const string Table = "catalog.medicine_categories";

    public async Task<Page<CategoryItem>> ListAsync(Actor actor, bool? isActive, Paging paging, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        var items = (await LoadAsync(s, actor)).Where(c => isActive is null || c.IsActive == isActive).ToList();
        return new Page<CategoryItem>([.. items.Skip(paging.Offset).Take(paging.Size)], paging.Number, paging.Size, items.Count);
    }

    public async Task<IReadOnlyList<CategoryNode>> TreeAsync(Actor actor, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        var children = (await LoadAsync(s, actor)).ToLookup(c => c.ParentId);
        List<CategoryNode> Under(Guid? parentId)
            => [.. children[parentId].Select(c => new CategoryNode(c.Id, c.NameEn, c.NameAr, c.Level, c.SortOrder, c.IsActive, c.Etag, Under(c.Id)))];
        return Under(null);
    }

    public async Task<Result<CategoryItem>> GetAsync(Actor actor, Guid id, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return Find(await LoadAsync(s, actor), id);
    }

    public Task<Result<CategoryItem>> CreateAsync(Actor actor, CategoryInput input, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            var all = await LockAsync(s, actor);
            if (Validate(input, all, currentParentId: null) is { } invalid)
            {
                return Result<CategoryItem>.Failure(invalid);
            }

            var tree = Tree(all);
            if (tree.CheckNew(input.ParentId) != CategoryPlacement.Valid)
            {
                return Result<CategoryItem>.Failure(CatalogErrors.CategoryTooDeep);
            }

            var id = Guid.CreateVersion7();
            await s.ExecuteAsync($"""
                INSERT INTO {Table} (id, organization_id, parent_id, name_en, name_ar, normalized_name_en, normalized_name_ar, level, sort_order, created_by)
                VALUES (@id, @o, @parent, @en, @ar, @nen, @nar, @level, @sort, @u)
                """, Parameters(actor, id, input, tree.LevelUnder(input.ParentId)));
            return Find(await LoadAsync(s, actor), id);
        }, ct);

    /// <summary>Renames, reorders or moves a category; a move changes the level of the whole subtree.</summary>
    public Task<Result<CategoryItem>> UpdateAsync(Actor actor, Guid id, CategoryInput input, string? ifMatch, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            var all = await LockAsync(s, actor);
            var found = Find(all, id);
            if (found.Error is not null)
            {
                return found;
            }

            var current = found.Value!;
            if ((ETags.Check(ifMatch, current.Etag) ?? Validate(input, all, current.ParentId)) is { } refused)
            {
                return Result<CategoryItem>.Failure(refused);
            }

            var tree = Tree(all);
            switch (tree.CheckMove(id, input.ParentId))
            {
                case CategoryPlacement.Cycle: return Result<CategoryItem>.Failure(CatalogErrors.CategoryCycle);
                case CategoryPlacement.TooDeep: return Result<CategoryItem>.Failure(CatalogErrors.CategoryTooDeep);
            }

            var level = tree.LevelUnder(input.ParentId);
            await s.ExecuteAsync($"""
                UPDATE {Table} SET parent_id = @parent, name_en = @en, name_ar = @ar, normalized_name_en = @nen, normalized_name_ar = @nar,
                    level = @level, sort_order = @sort, updated_at = now(), updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, Parameters(actor, id, input, level));
            if (level != current.Level)
            {
                await s.ExecuteAsync($"UPDATE {Table} SET level = level + @delta WHERE organization_id = @o AND id = ANY(@ids)",
                    ("delta", level - current.Level), ("o", actor.OrganizationId), ("ids", tree.Subtree(id).Where(c => c != id).ToArray()));
            }

            return Find(await LoadAsync(s, actor), id);
        }, ct);

    /// <summary>An active category never sits under an inactive one, so children are deactivated first and parents reactivated first.</summary>
    public Task<Result<CategoryItem>> SetActiveAsync(Actor actor, Guid id, bool active, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            var all = await LockAsync(s, actor);
            var found = Find(all, id);
            if (found.Error is not null || found.Value!.IsActive == active)
            {
                return found;
            }

            if (!active && all.Any(c => c.ParentId == id && c.IsActive))
            {
                return Result<CategoryItem>.Failure(CatalogErrors.CategoryHasActiveChildren);
            }

            if (active && all.Any(c => c.Id == found.Value.ParentId && !c.IsActive))
            {
                return Result<CategoryItem>.Failure(CatalogErrors.ReferenceInactive);
            }

            await s.ExecuteAsync($"UPDATE {Table} SET is_active = @a, updated_at = now(), updated_by = @u WHERE organization_id = @o AND id = @id",
                ("a", active), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            return Find(await LoadAsync(s, actor), id);
        }, ct);

    public Task<Result> DeleteAsync(Actor actor, Guid id, CancellationToken ct) => ReferenceDataService.DeleteAsync(db, actor, Table, id, ct);

    private static Error? Validate(CategoryInput input, List<CategoryItem> all, Guid? currentParentId)
    {
        var errors = new FieldErrors();
        errors.Names(input.NameEn, input.NameAr, 100);
        if (input.ParentId is not null && input.ParentId != currentParentId)
        {
            var parent = all.Find(c => c.Id == input.ParentId);
            errors.AddIf(parent is null, "parentId", "CATALOG.REFERENCE_DATA_NOT_FOUND");
            errors.AddIf(parent is { IsActive: false }, "parentId", "CATALOG.REFERENCE_DATA_INACTIVE");
        }

        return errors.ToError();
    }

    private static CategoryTree Tree(List<CategoryItem> all) => new(all.ToDictionary(c => c.Id, c => c.ParentId));

    private static Result<CategoryItem> Find(List<CategoryItem> all, Guid id)
        => all.Find(c => c.Id == id) is { } item ? Result<CategoryItem>.Success(item) : Result<CategoryItem>.Failure(CatalogErrors.ReferenceNotFound);

    /// <summary>All categories, which nobody else can change until the transaction ends.</summary>
    internal static async Task<List<CategoryItem>> LockAsync(DbSession s, Actor actor)
    {
        await s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('catalog.categories:' || @o::text, 0))", ("o", actor.OrganizationId));
        return await LoadAsync(s, actor);
    }

    internal static Task<List<CategoryItem>> LoadAsync(DbSession s, Actor actor)
        => s.QueryAsync($"SELECT id, parent_id, name_en, name_ar, level, sort_order, is_active, xmin::text AS etag FROM {Table} WHERE organization_id = @o ORDER BY level, sort_order, normalized_name_en, id",
            r => new CategoryItem(r.Get<Guid>("id"), r.Get<Guid?>("parent_id"), r.Get<string>("name_en")!, r.Get<string>("name_ar"), r.Get<short>("level"), r.Get<int>("sort_order"), r.Get<bool>("is_active"), r.ETag()),
            ("o", actor.OrganizationId));

    private static (string, object?)[] Parameters(Actor actor, Guid id, CategoryInput input, int level) =>
    [
        ("id", id), ("o", actor.OrganizationId), ("u", actor.UserId), ("parent", input.ParentId), ("en", input.NameEn.Clean()), ("ar", input.NameAr.Clean()),
        ("nen", input.NameEn.Normalized()), ("nar", input.NameAr.Normalized()), ("level", (short)level), ("sort", input.SortOrder ?? 0),
    ];
}
