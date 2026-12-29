using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>
/// The X- and Z-report: cash from the ledger, sales from their documents. Every amount is positive. The counted cash and the
/// variance are in <see cref="Session"/>.
/// </summary>
/// <param name="ExpensePayouts">Expenses paid from the drawer (US-09-15).</param>
/// <param name="ExpensePayoutReversals">Money of reversed expenses that came back into this drawer, also of expenses that another one paid.</param>
/// <param name="Type"><c>Z</c> for a closed session, <c>X</c> (not final) for an open one.</param>
public sealed record CashSessionReport(
    string Type, bool Final, CashSessionView Session, decimal OpeningFloat, decimal CashSales, decimal CashVoids, decimal CashRefunds, decimal CashIn, decimal CashOut, decimal ExpensePayouts, decimal ExpensePayoutReversals, decimal ExpectedCash, SalesFigures Sales);

public sealed class CashSessionReports(Db db)
{
    private static readonly Error Denied = new("IDENTITY.PERMISSION_DENIED", "The expected cash is not shown before the session is closed.", ErrorKind.Forbidden);

    public async Task<Result<CashSessionReport>> GetAsync(Actor actor, Guid branchId, Guid sessionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var found = await CashSessionService.GetAsync(s, actor, branchId, sessionId);
        if (!found.IsSuccess)
        {
            return Result<CashSessionReport>.Failure(found.Error!);
        }

        // Blind count: the owner of an open session never sees the expected cash, also when the owner is a manager.
        var session = found.Value!;
        var closed = session.Closing is not null;
        if (!closed && session.UserId == actor.UserId)
        {
            return Result<CashSessionReport>.Failure(Denied);
        }

        var totals = (await s.QueryAsync("SELECT type, sum(amount) FROM sales.cash_movements WHERE organization_id = @o AND cash_session_id = @id GROUP BY type",
            r => (Type: r.GetString(0), Sum: r.GetDecimal(1)), ("o", actor.OrganizationId), ("id", sessionId))).ToDictionary(t => t.Type, t => t.Sum);
        return Result<CashSessionReport>.Success(new CashSessionReport(closed ? "Z" : "X", closed, session, Total(CashMovementType.OpeningFloat), Total(CashMovementType.SaleCash),
            Total(CashMovementType.SaleVoid), Total(CashMovementType.RefundCash), Total(CashMovementType.CashIn), Total(CashMovementType.CashOut),
            Total(CashMovementType.ExpensePayout), Total(CashMovementType.ExpensePayoutReversal), totals.Values.Sum(),
            await SalesFigures.OfAsync(s, actor.OrganizationId, sessionId)));

        decimal Total(CashMovementType type) => Math.Abs(totals.GetValueOrDefault(type.ToString()));
    }
}
