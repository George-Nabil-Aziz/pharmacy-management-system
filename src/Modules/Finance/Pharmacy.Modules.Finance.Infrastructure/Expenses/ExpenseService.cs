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
/// Records and reverses expenses (US-09-14, US-09-15), and decides about large ones (US-09-16). Each is one transaction that runs at most once per key. Lock order: idempotency record, expense, cash session.
/// </summary>
public sealed class ExpenseService(Db db, ISettingsReader settings, IExpenseCash cash, IDomainEventPublisher events, TimeProvider clock)
{
    private const string EntityType = "Expense";
    private const string CashManage = "finance.cash.manage";

    public async Task<Result<Page<ExpenseView>>> ListAsync(Actor actor, Guid branchId, ExpenseFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new List<(string, string)>();
        if (filter.Status is not null && !ExpenseView.Statuses.Contains(filter.Status)) errors.Add(("status", "COMMON.VALUE_INVALID"));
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

    /// <summary>From the limit of the settings an expense waits for another person: until then it counts nowhere and no drawer has paid it (FR-09-038).</summary>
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
        var waits = expense.Amount >= await settings.GetAsync(PharmacySettings.ExpenseApprovalThreshold, actor.OrganizationId, null, ct); // never without a limit
        return await db.TransactOnceAsync(request, async s =>
        {
            // The lock keeps the category as it is until the expense is written.
            if (!await s.ScalarAsync<bool>("SELECT is_active FROM finance.expense_categories WHERE organization_id = @o AND id = @id FOR SHARE", ("o", actor.OrganizationId), ("id", expense.ExpenseCategoryId)))
            {
                return Result<ExpenseView>.Failure(Errors.Validation(("expenseCategoryId", ExpenseErrors.CategoryInactive)));
            }

            var (id, now) = (Guid.CreateVersion7(), clock.GetUtcNow());
            Guid? session = null;
            if (expense.FromDrawer && !waits)
            {
                var paid = await cash.PayAsync(s.Transaction!, new ExpenseCash(actor.OrganizationId, branchId, timeZone, actor.UserId, id, expense.Amount!.Value, now), s.Ct);
                if (paid.Refusal is { } refusal)
                {
                    return Result<ExpenseView>.Failure(Refused(refusal));
                }

                session = paid.CashSessionId;
            }

            await s.ExecuteAsync("""
                INSERT INTO finance.expenses (id, organization_id, branch_id, expense_category_id, amount, expense_date, payment_method, payment_source, cash_session_id, description, reference_number, status, recorded_at, recorded_by, recorded_by_name)
                VALUES (@id, @o, @b, @category, @amount, @date, @method, @source, @session, @description, @reference, @status, @now, @u, @name)
                """, ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("category", expense.ExpenseCategoryId), ("amount", expense.Amount), ("date", expense.ExpenseDate), ("method", expense.PaymentMethod),
                ("source", expense.PaymentSource), ("session", session), ("description", expense.Description), ("reference", expense.ReferenceNumber), ("status", waits ? ExpenseView.Pending : ExpenseView.Approved), ("now", now), ("u", actor.UserId), ("name", actor.FullName));
            await s.AuditAsync(actor, "FINANCE.EXPENSE_RECORDED", EntityType, id,
                after: new { expense.ExpenseCategoryId, expense.Amount, expense.ExpenseDate, expense.PaymentMethod, expense.PaymentSource, cashSessionId = session, expense.Description, expense.ReferenceNumber, status = waits ? ExpenseView.Pending : ExpenseView.Approved }, branchId: branchId);
            if (waits)
            {
                await NotifyAsync(s, actor, branchId, id, NotificationType.ExpensePendingApproval, new() { ["userName"] = actor.FullName, ["amount"] = expense.Amount }, except: actor.UserId);
            }

            return Result<ExpenseView>.Success((await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id))!);
        }, ct);
    }

    /// <summary>
    /// The expense counts from now on, on its own day. The money leaves the open drawer of the person who recorded it, who pays the bill; the approver
    /// may be anywhere (FR-09-036).
    /// </summary>
    public Task<Result<ExpenseView>> ApproveAsync(Actor actor, Guid branchId, Guid id, IdempotentRequest request, CancellationToken ct)
        => DecideAsync(actor, branchId, id, request, async (s, expense, now) =>
        {
            Guid? session = null;
            if (expense.PaymentSource == ExpenseInput.Drawer)
            {
                var timeZone = actor.Branches.First(b => b.Id == branchId).TimeZone;
                var paid = await cash.PayAsync(s.Transaction!, new ExpenseCash(actor.OrganizationId, branchId, timeZone, expense.RecordedByUserId, id, expense.Amount, now), s.Ct);
                if (paid.Refusal is { } refusal)
                {
                    return refusal == ExpenseCashRefusal.NoOpenSession ? ExpenseErrors.PayerSessionNotOpen : ExpenseErrors.NotEnoughCash;
                }

                session = paid.CashSessionId;
            }

            await s.ExecuteAsync("UPDATE finance.expenses SET status = 'Approved', approved_at = @now, approved_by = @u, approved_by_name = @name, cash_session_id = @session WHERE organization_id = @o AND id = @id",
                ("now", now), ("u", actor.UserId), ("name", actor.FullName), ("session", session), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "FINANCE.EXPENSE_CHANGED", EntityType, id, before: new { expense.Status }, after: new { status = ExpenseView.Approved, expense.Amount, recordedBy = expense.RecordedByUserId, cashSessionId = session }, branchId: branchId);
            await NotifyAsync(s, actor, branchId, id, NotificationType.ExpenseApproved, new() { ["amount"] = expense.Amount }, to: expense.RecordedByUserId);
            return null;
        }, ct);

    public async Task<Result<ExpenseView>> RejectAsync(Actor actor, Guid branchId, Guid id, string? reason, IdempotentRequest request, CancellationToken ct)
    {
        var clean = CleanReason(reason);
        return clean is null ? Result<ExpenseView>.Failure(ReasonInvalid) : await DecideAsync(actor, branchId, id, request, async (s, expense, now) =>
        {
            await s.ExecuteAsync("UPDATE finance.expenses SET status = 'Rejected', rejected_at = @now, rejected_by = @u, rejected_by_name = @name, rejection_reason = @reason WHERE organization_id = @o AND id = @id",
                ("now", now), ("u", actor.UserId), ("name", actor.FullName), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "FINANCE.EXPENSE_CHANGED", EntityType, id, before: new { expense.Status }, after: new { status = ExpenseView.Rejected, expense.Amount, recordedBy = expense.RecordedByUserId, reason = clean }, branchId: branchId);
            await NotifyAsync(s, actor, branchId, id, NotificationType.ExpenseRejected, new() { ["amount"] = expense.Amount, ["reason"] = clean }, to: expense.RecordedByUserId);
            return null;
        }, ct);
    }

    /// <summary>One decision about a waiting expense, never by the person who recorded it (BR-09-013).</summary>
    private Task<Result<ExpenseView>> DecideAsync(Actor actor, Guid branchId, Guid id, IdempotentRequest request, Func<DbSession, ExpenseView, DateTimeOffset, Task<Error?>> decide, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return db.TransactOnceAsync(request, async s =>
        {
            var expense = await LockAsync(s, actor, branchId, id);
            var error = expense is null ? ExpenseErrors.NotFound
                : expense.RecordedByUserId == actor.UserId ? ExpenseErrors.SelfApproval
                : expense.Status != ExpenseView.Pending ? ExpenseErrors.NotPending
                : await decide(s, expense, clock.GetUtcNow());
            return error is null ? Result<ExpenseView>.Success((await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id))!) : Result<ExpenseView>.Failure(error);
        }, ct);
    }

    private Task NotifyAsync(DbSession s, Actor actor, Guid branchId, Guid id, string type, Dictionary<string, object?> parameters, Guid? to = null, Guid? except = null)
        => events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, type, parameters, EntityType, id, RecipientUserId: to, EventKey: id.ToString(), ExceptUserIds: except is null ? null : [except.Value]), s.Ct);

    private static async Task<ExpenseView?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        await s.ExecuteAsync("SELECT 1 FROM finance.expenses WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, id);
    }

    private static string? CleanReason(string? reason) => ExpenseInput.Clean(reason) is { Length: >= 5 and <= 500 } clean ? clean : null;

    private static Error ReasonInvalid => Errors.Validation(("reason", ExpenseErrors.FieldInvalid));

    /// <summary>
    /// The expense stays on its own day; the reversal lowers the expenses of today (BR-09-012). Money that came from a drawer goes into the
    /// open drawer of the user who reverses, because the session that paid is usually closed, and a closed one never changes.
    /// </summary>
    public async Task<Result<ExpenseView>> ReverseAsync(Actor actor, Guid branchId, Guid id, string? reason, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (CleanReason(reason) is not { } clean)
        {
            return Result<ExpenseView>.Failure(ReasonInvalid);
        }

        var timeZone = actor.Branches.First(b => b.Id == branchId).TimeZone;
        return await db.TransactOnceAsync(request, async s =>
        {
            var expense = await LockAsync(s, actor, branchId, id);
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
