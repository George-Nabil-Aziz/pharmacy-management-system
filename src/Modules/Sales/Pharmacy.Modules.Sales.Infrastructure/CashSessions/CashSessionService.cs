using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

public sealed record OpenCashSessionInput(decimal? OpeningFloat);

/// <param name="From">First opening business date.</param>
/// <param name="To">Last opening business date.</param>
public sealed record CashSessionQuery(string? Status, Guid? UserId, DateOnly? From, DateOnly? To);

/// <summary>Opening and reading cash sessions (US-06-08, US-06-10).</summary>
public sealed class CashSessionService(Db db, TimeProvider clock, CashLedger ledger)
{
    internal const string Manage = "sales.cash-sessions.manage";
    internal const string FinanceReports = "reports.finance.read";

    private static readonly Error AlreadyOpen = new("SALES.CASH_SESSION_ALREADY_OPEN", "You already have an open cash session in this branch.", ErrorKind.Conflict);

    public async Task<Result<CashSessionView>> OpenAsync(Actor actor, Guid branchId, OpenCashSessionInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!CashRules.IsOpeningFloat(input.OpeningFloat))
        {
            return Result<CashSessionView>.Failure(Errors.Validation(("openingFloat", "SALES.AMOUNT_INVALID")));
        }

        return await db.TransactOnceAsync(request, async s =>
        {
            var session = new LockedCashSession(Guid.CreateVersion7(), branchId, actor.UserId, actor.FullName);
            try
            {
                await s.ExecuteAsync("""
                    INSERT INTO sales.cash_sessions (id, organization_id, branch_id, user_id, user_name, opened_at, opening_business_date, opening_float)
                    VALUES (@id, @o, @b, @u, @name, @now, @date, @float)
                    """, ("id", session.Id), ("o", actor.OrganizationId), ("b", branchId), ("u", actor.UserId), ("name", actor.FullName), ("now", clock.GetUtcNow()),
                    ("date", ledger.BusinessDateNow(actor, branchId)), ("float", input.OpeningFloat));
            }
            catch (PostgresException ex) when (ex.ConstraintName == "uq_cash_sessions_open")
            {
                return Result<CashSessionView>.Failure(AlreadyOpen);
            }

            await ledger.AppendAsync(s, actor, session, new CashMovement(CashMovementType.OpeningFloat, input.OpeningFloat!.Value, "CashSession", session.Id));
            await s.AuditAsync(actor, "SALES.CASH_SESSION_OPENED", "CashSession", session.Id, after: new { input.OpeningFloat }, branchId: branchId);
            return Result<CashSessionView>.Success((await CashSessionView.FindAsync(s, actor.OrganizationId, branchId, session.Id))!);
        }, ct);
    }

    /// <summary>The user's own open session in the branch; 404 when there is none, and the POS then asks to open one.</summary>
    public async Task<Result<CashSessionView>> CurrentAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var open = await CashSessionView.QueryAsync(s, "WHERE organization_id = @o AND branch_id = @b AND user_id = @u AND status = 'Open'", ("o", actor.OrganizationId), ("b", branchId), ("u", actor.UserId));
        return open is [var session] ? Result<CashSessionView>.Success(session) : Result<CashSessionView>.Failure(CashLedger.NotFound);
    }

    /// <summary>A session of the user, or any session of the branch for a manager or an accountant.</summary>
    public async Task<Result<CashSessionView>> GetAsync(Actor actor, Guid branchId, Guid sessionId, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await GetAsync(s, actor, branchId, sessionId);
    }

    public async Task<Result<Page<CashSessionView>>> ListAsync(Actor actor, Guid branchId, CashSessionQuery query, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(paging);
        var errors = new List<(string, string)>();
        if (query.Status is not (null or "Open" or "Closed")) errors.Add(("status", "COMMON.VALUE_INVALID"));
        if (query.From > query.To) errors.Add(("from", "COMMON.DATE_RANGE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<Page<CashSessionView>>.Failure(Errors.Validation([.. errors]));
        }

        const string where = """
            WHERE organization_id = @o AND branch_id = @b AND (@status::text IS NULL OR status = @status) AND (@u::uuid IS NULL OR user_id = @u)
              AND (@from::date IS NULL OR opening_business_date >= @from) AND (@to::date IS NULL OR opening_business_date <= @to)
            """;
        (string, object?)[] filter = [("o", actor.OrganizationId), ("b", branchId), ("status", query.Status), ("u", query.UserId), ("from", query.From), ("to", query.To)];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM sales.cash_sessions " + where, filter);
        var items = await CashSessionView.QueryAsync(s, where + " ORDER BY opened_at DESC, id LIMIT @limit OFFSET @offset", [.. filter, ("limit", paging.Size), ("offset", paging.Offset)]);
        return Result<Page<CashSessionView>>.Success(new Page<CashSessionView>(items, paging.Number, paging.Size, total));
    }

    internal static async Task<Result<CashSessionView>> GetAsync(DbSession s, Actor actor, Guid branchId, Guid sessionId)
    {
        var session = await CashSessionView.FindAsync(s, actor.OrganizationId, branchId, sessionId);
        return session is null ? Result<CashSessionView>.Failure(CashLedger.NotFound)
            : session.UserId != actor.UserId && !actor.Can(Manage) && !actor.Can(FinanceReports) ? Result<CashSessionView>.Failure(CashLedger.NotOwned)
            : Result<CashSessionView>.Success(session);
    }
}
