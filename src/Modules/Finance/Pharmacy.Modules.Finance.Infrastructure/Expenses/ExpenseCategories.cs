using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

public sealed record ExpenseCategoryInput(string? NameAr, string? NameEn);

/// <summary><see cref="ETag"/> is part of the body because categories are read as a list.</summary>
public sealed record ExpenseCategoryView(Guid Id, string NameAr, string NameEn, bool IsActive, string ETag);

/// <summary>What the pharmacy spends money on, the same for all branches (US-09-14). A category is deactivated, never deleted: old expenses name it.</summary>
public sealed class ExpenseCategories(Db db, TimeProvider clock)
{
    private const string EntityType = "ExpenseCategory";
    private const string Changed = "FINANCE.EXPENSE_CATEGORY_CHANGED";
    private const string Select = "SELECT id, name_ar, name_en, is_active, xmin::text AS etag FROM finance.expense_categories WHERE organization_id = @o";

    public async Task<IReadOnlyList<ExpenseCategoryView>> ListAsync(Actor actor, bool? isActive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync(Select + " AND (@active::boolean IS NULL OR is_active = @active) ORDER BY is_active DESC, name_ar, id", Map, ("o", actor.OrganizationId), ("active", isActive));
    }

    public Task<Result<ExpenseCategoryView>> CreateAsync(Actor actor, ExpenseCategoryInput input, CancellationToken ct) => SaveAsync(input, async (s, names) =>
    {
        var id = Guid.CreateVersion7();
        await s.ExecuteAsync("""
            INSERT INTO finance.expense_categories (id, organization_id, name_ar, name_en, created_at, created_by, updated_at, updated_by) VALUES (@id, @o, @ar, @en, @now, @u, @now, @u)
            """, ("id", id), ("o", actor.OrganizationId), ("ar", names.NameAr), ("en", names.NameEn), ("now", clock.GetUtcNow()), ("u", actor.UserId));
        await s.AuditAsync(actor, Changed, EntityType, id, after: new { names.NameAr, names.NameEn, isActive = true });
        return Result<ExpenseCategoryView>.Success((await FindAsync(s, actor, id))!);
    }, ct);

    public Task<Result<ExpenseCategoryView>> RenameAsync(Actor actor, Guid id, ExpenseCategoryInput input, string ifMatch, CancellationToken ct) => SaveAsync(input, async (s, names) =>
    {
        var before = await FindAsync(s, actor, id, " FOR UPDATE");
        if (before is null || before.ETag != ifMatch)
        {
            return Result<ExpenseCategoryView>.Failure(before is null ? ExpenseErrors.CategoryNotFound : Errors.Concurrency);
        }

        await s.ExecuteAsync("UPDATE finance.expense_categories SET name_ar = @ar, name_en = @en, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id",
            ("ar", names.NameAr), ("en", names.NameEn), ("now", clock.GetUtcNow()), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
        await s.AuditAsync(actor, Changed, EntityType, id, before: new { before.NameAr, before.NameEn }, after: new { names.NameAr, names.NameEn });
        return Result<ExpenseCategoryView>.Success((await FindAsync(s, actor, id))!);
    }, ct);

    /// <summary>An inactive category takes no new expenses. Asking for the state it already has changes nothing.</summary>
    public Task<Result<ExpenseCategoryView>> SetActiveAsync(Actor actor, Guid id, bool active, CancellationToken ct) => db.TransactAsync(async s =>
    {
        var before = await FindAsync(s, actor, id, " FOR UPDATE");
        if (before is null)
        {
            return Result<ExpenseCategoryView>.Failure(ExpenseErrors.CategoryNotFound);
        }

        if (before.IsActive == active)
        {
            return Result<ExpenseCategoryView>.Success(before);
        }

        await s.ExecuteAsync("UPDATE finance.expense_categories SET is_active = @a, deactivated_at = CASE WHEN @a THEN NULL ELSE @now END, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id",
            ("a", active), ("now", clock.GetUtcNow()), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
        await s.AuditAsync(actor, Changed, EntityType, id, before: new { before.IsActive }, after: new { isActive = active });
        return Result<ExpenseCategoryView>.Success((await FindAsync(s, actor, id))!);
    }, ct);

    private async Task<Result<ExpenseCategoryView>> SaveAsync(ExpenseCategoryInput input, Func<DbSession, (string NameAr, string NameEn), Task<Result<ExpenseCategoryView>>> save, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var (ar, en) = (input.NameAr?.Trim() ?? "", input.NameEn?.Trim() ?? "");
        (string Field, string Code)[] errors = [.. new[] { ("nameAr", ar), ("nameEn", en) }.Where(n => n.Item2.Length is < 1 or > 100).Select(n => (n.Item1, ExpenseErrors.CategoryNameInvalid))];
        if (errors.Length > 0)
        {
            return Result<ExpenseCategoryView>.Failure(Errors.Validation(errors));
        }

        try
        {
            return await db.TransactAsync(s => save(s, (ar, en)), ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Result<ExpenseCategoryView>.Failure(ExpenseErrors.CategoryNameDuplicate);
        }
    }

    private static Task<ExpenseCategoryView?> FindAsync(DbSession s, Actor actor, Guid id, string locked = "")
        => s.FirstAsync(Select + " AND id = @id" + locked, Map, ("o", actor.OrganizationId), ("id", id));

    private static ExpenseCategoryView Map(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.ETag());
}
