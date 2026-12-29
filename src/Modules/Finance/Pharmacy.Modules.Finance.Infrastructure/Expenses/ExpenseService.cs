using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

/// <param name="From">First expense date.</param>
public sealed record ExpenseFilter(DateOnly? From, DateOnly? To, Guid? CategoryId, string? Status, string? PaymentMethod, string? PaymentSource, int? Page, int? PageSize);

/// <summary>
/// Records and reverses expenses (US-09-14, US-09-15). Each is one transaction that runs at most once per key. Lock order: idempotency record, expense, cash session.
/// </summary>
public sealed class ExpenseService(Db db, ISettingsReader settings, IExpenseCash cash, TimeProvider clock)
{
    private const string EntityType = "Expense";
    private const string CashManage = "finance.cash.manage";

    public async Task<Result<Page<ExpenseView>>> ListAsync(Actor actor, Guid branchId, ExpenseFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new List<(string, string)>();
        if (filter.Status is not (null or ExpenseView.Approved or ExpenseView.Reversed)) errors.Add(("status", "COMMON.VALUE_INVALID"));
        if (filter.PaymentMethod is not null && !ExpenseInput.Methods.Contains(filter.PaymentMethod)) errors.Add(("paymentMethod", "COMMON.VALUE_INVALID"));
        if (filter.PaymentSource is not null && !ExpenseInput.Sources.Contains(filter.PaymentSource)) errors.Add(("paymentSource", "COMMON.VALUE_INVALID"));
        if (filter.From > filter.To) errors.Add(("from", "COMMON.DATE_RANGE_INVALID"));
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : paging.Error) is { } invalid)
        {
            return Result<Page<ExpenseView>>.Failure(invalid);
        }

        const string where = ExpenseView.From + """
             AND (@from::date IS NULL OR e.expense_date >= @from) AND (@to::date IS NULL OR e.expense_date <= @to) AND (@category::uuid IS NULL OR e.expense_category_id = @category)
             AND (@status::text IS NULL OR e.status = @status) AND (@method::text IS NULL OR e.payment_method = @method) AND (@source::text IS NULL OR e.payment_source = @source)
            """;
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("from", filter.From), ("to", filter.To), ("category", filter.CategoryId), ("status", filter.Status), ("method", filter.PaymentMethod), ("source", filter.PaymentSource),
            ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + where, parameters);
        var items = await s.QueryAsync($"{ExpenseView.Columns}{where} ORDER BY e.expense_date DESC, e.recorded_at DESC, e.id LIMIT @limit OFFSET @offset", ExpenseView.Map, parameters);
        return Result<Page<ExpenseView>>.Success(new Page<ExpenseView>(items, paging.Value.Number, paging.Value.Size, total));
    }

    public async Task<Result<ExpenseView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        return await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id) is { } expense ? Result<ExpenseView>.Success(expense) : Result<ExpenseView>.Failure(ExpenseErrors.NotFound);
    }

    public async Task<Result<ExpenseView>> RecordAsync(Actor actor, Guid branchId, ExpenseInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var timeZone = actor.Branches.First(b => b.Id == branchId).TimeZone;
        var today = new BusinessCalendar(clock).BusinessDateNow(timeZone);
        var valid = input.Validate(today, await settings.GetAsync(PharmacySettings.ExpenseBackdateDays, actor.OrganizationId, null, ct));
        if (!valid.IsSuccess)
        {
            return Result<ExpenseView>.Failure(valid.Error!);
        }

        if (input.FromDrawer && !actor.Can(CashManage))
        {
            return Result<ExpenseView>.Failure(ExpenseErrors.CashDenied);
        }

        var expense = valid.Value!;
        return await db.TransactOnceAsync(request, async s =>
        {
            // The lock keeps the category as it is until the expense is written.
            if (!await s.ScalarAsync<bool>("SELECT is_active FROM finance.expense_categories WHERE organization_id = @o AND id = @id FOR SHARE", ("o", actor.OrganizationId), ("id", expense.ExpenseCategoryId)))
            {
                return Result<ExpenseView>.Failure(Errors.Validation(("expenseCategoryId", ExpenseErrors.CategoryInactive)));
            }

            var (id, now) = (Guid.CreateVersion7(), clock.GetUtcNow());
            Guid? session = null;
            if (expense.FromDrawer)
            {
                var paid = await cash.PayAsync(s.Transaction!, new ExpenseCash(actor.OrganizationId, branchId, timeZone, actor.UserId, id, expense.Amount!.Value, now), s.Ct);
                if (paid.Refusal is { } refusal)
                {
                    return Result<ExpenseView>.Failure(Refused(refusal));
                }

                session = paid.CashSessionId;
            }

            await s.ExecuteAsync("""
                INSERT INTO finance.expenses (id, organization_id, branch_id, expense_category_id, amount, expense_date, payment_method, payment_source, cash_session_id, description, reference_number, recorded_at, recorded_by, recorded_by_name)
                VALUES (@id, @o, @b, @category, @amount, @date, @method, @source, @session, @description, @reference, @now, @u, @name)
                """, ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("category", expense.ExpenseCategoryId), ("amount", expense.Amount), ("date", expense.ExpenseDate), ("method", expense.PaymentMethod),
                ("source", expense.PaymentSource), ("session", session), ("description", expense.Description), ("reference", expense.ReferenceNumber), ("now", now), ("u", actor.UserId), ("name", actor.FullName));
            await s.AuditAsync(actor, "FINANCE.EXPENSE_RECORDED", EntityType, id,
                after: new { expense.ExpenseCategoryId, expense.Amount, expense.ExpenseDate, expense.PaymentMethod, expense.PaymentSource, cashSessionId = session, expense.Description, expense.ReferenceNumber }, branchId: branchId);
            return Result<ExpenseView>.Success((await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id))!);
        }, ct);
    }

    /// <summary>
    /// The expense stays on its own day; the reversal lowers the expenses of today (BR-09-012). Money that came from a drawer goes into the
    /// open drawer of the user who reverses, because the session that paid is usually closed, and a closed one never changes.
    /// </summary>
    public async Task<Result<ExpenseView>> ReverseAsync(Actor actor, Guid branchId, Guid id, string? reason, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var clean = ExpenseInput.Clean(reason);
        if (clean is not { Length: >= 5 and <= 500 })
        {
            return Result<ExpenseView>.Failure(Errors.Validation(("reason", ExpenseErrors.FieldInvalid)));
        }

        var timeZone = actor.Branches.First(b => b.Id == branchId).TimeZone;
        return await db.TransactOnceAsync(request, async s =>
        {
            await s.ExecuteAsync("SELECT 1 FROM finance.expenses WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("b", branchId), ("id", id));
            var expense = await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id);
            var fromDrawer = expense?.PaymentSource == ExpenseInput.Drawer;
            var error = expense is null ? ExpenseErrors.NotFound
                : fromDrawer && !actor.Can(CashManage) ? ExpenseErrors.CashDenied
                : expense.Status != ExpenseView.Approved ? ExpenseErrors.NotReversible
                : null;
            if (error is not null)
            {
                return Result<ExpenseView>.Failure(error);
            }

            var now = clock.GetUtcNow();
            Guid? session = null;
            if (fromDrawer)
            {
                var back = await cash.PutBackAsync(s.Transaction!, new ExpenseCash(actor.OrganizationId, branchId, timeZone, actor.UserId, id, expense!.Amount, now), s.Ct);
                if (back.Refusal is { } refusal)
                {
                    return Result<ExpenseView>.Failure(Refused(refusal));
                }

                session = back.CashSessionId;
            }

            await s.ExecuteAsync("""
                UPDATE finance.expenses SET status = 'Reversed', reversed_at = @now, reversed_by = @u, reversed_by_name = @name, reversal_business_date = @date, reversal_reason = @reason, reversal_cash_session_id = @session
                WHERE organization_id = @o AND id = @id
                """, ("now", now), ("u", actor.UserId), ("name", actor.FullName), ("date", new BusinessCalendar(clock).BusinessDateOf(now, timeZone)), ("reason", clean), ("session", session), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "FINANCE.EXPENSE_CHANGED", EntityType, id, before: new { expense!.Status }, after: new { status = ExpenseView.Reversed, expense.Amount, reason = clean, cashSessionId = session }, branchId: branchId);
            return Result<ExpenseView>.Success((await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id))!);
        }, ct);
    }

    private static Error Refused(ExpenseCashRefusal refusal) => refusal == ExpenseCashRefusal.NoOpenSession ? ExpenseErrors.SessionNotOpen : ExpenseErrors.NotEnoughCash;
}
