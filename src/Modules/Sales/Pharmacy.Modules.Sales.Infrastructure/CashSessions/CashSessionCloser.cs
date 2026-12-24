using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <param name="Denominations">Optional; when given they must add up to <paramref name="CountedCash"/>.</param>
/// <param name="Reason">Only for a forced close: why the owner could not close the session.</param>
public sealed record CloseCashSessionInput(decimal? CountedCash, IReadOnlyList<DenominationCount>? Denominations, string? VarianceNote, string? Reason);

/// <summary>Blind close by the owner (US-06-10) and forced close by a manager (US-06-11).</summary>
public sealed class CashSessionCloser(Db db, TimeProvider clock, CashLedger ledger, ISettingsReader settings, IDomainEventPublisher events)
{
    private static readonly Error CountInvalid = new("SALES.CASH_COUNT_INVALID", "The counted cash is not valid or does not match the denominations.", ErrorKind.Unprocessable);
    private static readonly Error OwnSession = new("COMMON.VALIDATION_FAILED", "Close your own session with the normal close.", ErrorKind.Validation);

    // Does not say how large the difference is or in which direction: the count is blind.
    private static readonly Error NoteRequired = new("SALES.VARIANCE_REASON_REQUIRED", "The counted cash differs from the expected cash. Count again or explain the difference.", ErrorKind.Unprocessable);

    public async Task<Result<CashSessionView>> CloseAsync(Actor actor, Guid branchId, Guid sessionId, CloseCashSessionInput input, bool forced, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var (note, reason) = (Text.Clean(input.VarianceNote), forced ? Text.Clean(input.Reason) : null);
        var errors = new List<(string, string)>();
        if (note is { Length: < 5 or > 250 }) errors.Add(("varianceNote", "SALES.NOTE_INVALID"));
        if (forced && reason is not { Length: >= 10 and <= 250 }) errors.Add(("reason", "SALES.REASON_REQUIRED"));
        if (errors.Count > 0)
        {
            return Result<CashSessionView>.Failure(Errors.Validation([.. errors]));
        }

        if (!CashRules.IsCount(input.CountedCash, input.Denominations))
        {
            return Result<CashSessionView>.Failure(CountInvalid);
        }

        var tolerance = await settings.GetAsync(PharmacySettings.CashVarianceTolerance, actor.OrganizationId, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            // Waits for running sales of the session; they are then part of the expected cash.
            var locked = await CashLedger.LockOpenAsync(s, actor, branchId, sessionId, ownOnly: !forced);
            if (!locked.IsSuccess)
            {
                return Result<CashSessionView>.Failure(locked.Error!);
            }

            var session = locked.Value!;
            if (forced && session.UserId == actor.UserId)
            {
                return Result<CashSessionView>.Failure(OwnSession);
            }

            var expected = await CashLedger.ExpectedCashAsync(s, actor, session);
            var variance = input.CountedCash!.Value - expected;
            var aboveTolerance = CashRules.IsAboveTolerance(variance, tolerance);
            if (aboveTolerance && note is null)
            {
                return Result<CashSessionView>.Failure(NoteRequired);
            }

            await s.ExecuteAsync("""
                UPDATE sales.cash_sessions SET status = 'Closed', closing_type = @type, closed_at = @now, closed_by_user_id = @u, closed_by_name = @name, counted_cash = @counted,
                    denomination_breakdown = @denominations::jsonb, expected_cash = @expected, variance = @variance, variance_note = @note, force_close_reason = @reason
                WHERE organization_id = @o AND id = @id
                """, ("type", forced ? "Forced" : "Normal"), ("now", clock.GetUtcNow()), ("u", actor.UserId), ("name", actor.FullName), ("counted", input.CountedCash),
                ("denominations", input.Denominations is null ? null : JsonSerializer.Serialize(input.Denominations)), ("expected", expected), ("variance", variance), ("note", note),
                ("reason", reason), ("o", actor.OrganizationId), ("id", sessionId));
            await s.AuditAsync(actor, forced ? "SALES.CASH_SESSION_FORCE_CLOSED" : "SALES.CASH_SESSION_CLOSED", "CashSession", sessionId,
                after: new { cashierId = session.UserId, expectedCash = expected, input.CountedCash, variance, varianceNote = note, reason }, branchId: branchId);
            if (aboveTolerance)
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, NotificationType.CashVarianceAboveThreshold,
                    new Dictionary<string, object?> { ["cashierName"] = session.UserName, ["variance"] = variance, ["businessDate"] = ledger.BusinessDateNow(actor, branchId) }, "CashSession", sessionId), ct);
            }

            if (forced)
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, NotificationType.CashSessionForceClosed,
                    new Dictionary<string, object?> { ["managerName"] = actor.FullName, ["businessDate"] = ledger.BusinessDateNow(actor, branchId) }, "CashSession", sessionId, RecipientUserId: session.UserId), ct);
            }

            return Result<CashSessionView>.Success((await CashSessionView.FindAsync(s, actor.OrganizationId, branchId, sessionId))!);
        }, ct);
    }
}
