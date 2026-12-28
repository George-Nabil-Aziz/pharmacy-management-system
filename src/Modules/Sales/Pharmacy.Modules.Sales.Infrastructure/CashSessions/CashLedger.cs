using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>
/// An open session whose row is locked by the current transaction. Only <see cref="CashLedger.LockOpenAsync"/> and the
/// opening of a session create one, so whoever has it may append movements until the transaction ends.
/// </summary>
public sealed class LockedCashSession
{
    internal LockedCashSession(Guid id, Guid branchId, Guid userId, string userName) => (Id, BranchId, UserId, UserName) = (id, branchId, userId, userName);

    public Guid Id { get; }

    public Guid BranchId { get; }

    public Guid UserId { get; }

    public string UserName { get; }
}

/// <param name="Amount">Always positive; <see cref="CashMovementType"/> decides whether it is added or subtracted.</param>
/// <param name="SourceDocumentType">The document behind the movement, for example <c>Sale</c>; <c>CashSession</c> when there is none.</param>
/// <param name="At">Time of the document, so that both have the same business date also around midnight; now when there is none.</param>
public sealed record CashMovement(CashMovementType Type, decimal Amount, string SourceDocumentType, Guid SourceDocumentId, string? ReasonCategory = null, string? Note = null, DateTimeOffset? At = null);

public sealed record CashMovementView(Guid Id, Guid CashSessionId, string Type, decimal Amount, string? ReasonCategory, string? Note, DateOnly BusinessDate, DateTimeOffset OccurredAt, Guid UserId);

/// <summary>
/// The only code that writes cash movements. Sales, voids, refunds, expenses, cash in/out and closing all lock the session row
/// first, so they run one after the other: a movement is either part of the expected cash of the close or refused.
/// </summary>
public sealed class CashLedger(TimeProvider clock)
{
    internal static readonly Error NotFound = new("COMMON.NOT_FOUND", "The cash session was not found.", ErrorKind.NotFound);
    internal static readonly Error NotOwned = new("SALES.CASH_SESSION_NOT_OWNED", "The cash session belongs to another user.", ErrorKind.Forbidden);
    internal static readonly Error NotOpen = new("SALES.CASH_SESSION_NOT_OPEN", "The cash session is closed.", ErrorKind.Conflict);

    private sealed record Row(Guid UserId, string UserName, string Status);

    /// <summary>
    /// Locks the session until the transaction ends. In the lock order of SPEC-06 §7.3 it comes right after the
    /// idempotency record (and the sale, for voids and returns).
    /// </summary>
    /// <param name="ownOnly">True when only the owner of the session may do this: sell, refund and close.</param>
    public static async Task<Result<LockedCashSession>> LockOpenAsync(DbSession s, Actor actor, Guid branchId, Guid sessionId, bool ownOnly)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(actor);
        var row = await s.FirstAsync("SELECT user_id, user_name, status FROM sales.cash_sessions WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE",
            r => new Row(r.GetGuid(0), r.GetString(1), r.GetString(2)), ("o", actor.OrganizationId), ("b", branchId), ("id", sessionId));
        var error = row is null ? NotFound
            : ownOnly && row.UserId != actor.UserId ? NotOwned
            : row.Status != "Open" ? NotOpen : null;
        return error is null ? Result<LockedCashSession>.Success(new LockedCashSession(sessionId, branchId, row!.UserId, row.UserName)) : Result<LockedCashSession>.Failure(error);
    }

    /// <summary>The own open session of a user in the branch, locked like above; null when there is none.</summary>
    public static Task<LockedCashSession?> LockOwnOpenAsync(DbSession s, Guid organizationId, Guid branchId, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.FirstAsync("SELECT id, user_name FROM sales.cash_sessions WHERE organization_id = @o AND branch_id = @b AND user_id = @u AND status = 'Open' FOR UPDATE",
            r => new LockedCashSession(r.GetGuid(0), branchId, userId, r.GetString(1)), ("o", organizationId), ("b", branchId), ("u", userId));
    }

    /// <summary>
    /// The sum of the movements. It stays correct until the transaction ends, so check a cash payment against it before
    /// appending. Never show it to the owner of the session (blind count).
    /// </summary>
    public static Task<decimal> ExpectedCashAsync(DbSession s, Actor actor, LockedCashSession session)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return ExpectedCashAsync(s, actor.OrganizationId, session);
    }

    internal static Task<decimal> ExpectedCashAsync(DbSession s, Guid organizationId, LockedCashSession session)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(session);
        return s.ScalarAsync<decimal>("SELECT coalesce(sum(amount), 0) FROM sales.cash_movements WHERE organization_id = @o AND cash_session_id = @id", ("o", organizationId), ("id", session.Id));
    }

    /// <summary>Adds a movement to the locked session, in the same transaction. The caller audits its own operation.</summary>
    public Task<CashMovementView> AppendAsync(DbSession s, Actor actor, LockedCashSession session, CashMovement movement)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(session);
        return AppendAsync(s, actor.OrganizationId, actor.UserId, actor.Branches.First(b => b.Id == session.BranchId).TimeZone, session, movement);
    }

    internal async Task<CashMovementView> AppendAsync(DbSession s, Guid organizationId, Guid userId, string timeZone, LockedCashSession session, CashMovement movement)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(movement);
        var at = movement.At ?? clock.GetUtcNow();
        var view = new CashMovementView(Guid.CreateVersion7(), session.Id, movement.Type.ToString(), movement.Type.LedgerAmount(movement.Amount), movement.ReasonCategory, movement.Note,
            new BusinessCalendar(clock).BusinessDateOf(at, timeZone), at, userId);
        await s.ExecuteAsync("""
            INSERT INTO sales.cash_movements (id, organization_id, branch_id, cash_session_id, type, amount, reason_category, note, source_document_type, source_document_id, business_date, occurred_at, user_id)
            VALUES (@id, @o, @b, @session, @type, @amount, @category, @note, @documentType, @document, @date, @at, @u)
            """, ("id", view.Id), ("o", organizationId), ("b", session.BranchId), ("session", session.Id), ("type", view.Type), ("amount", view.Amount), ("category", view.ReasonCategory),
            ("note", view.Note), ("documentType", movement.SourceDocumentType), ("document", movement.SourceDocumentId), ("date", view.BusinessDate), ("at", view.OccurredAt), ("u", userId));
        return view;
    }

    /// <summary>BR-06-029: the date in the time zone of the branch, which must be one of the user's branches.</summary>
    internal DateOnly BusinessDateNow(Actor actor, Guid branchId) => new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
}
