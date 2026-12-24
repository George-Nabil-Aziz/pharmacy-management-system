using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Domain;

namespace Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;

/// <param name="CurrentValue">How many numbers were given out in the year; 0 when there is none yet.</param>
public sealed record DocumentSequence(string DocumentType, string Prefix, int Year, int CurrentValue, string? LastNumber);

/// <summary>Read-only view of the counters of a branch (US-02-08-AC5). Nothing can change them but the posting of a document.</summary>
public sealed class DocumentSequences(Db db, TimeProvider clock)
{
    /// <param name="year">The current business year of the branch when it is missing.</param>
    public async Task<Result<IReadOnlyList<DocumentSequence>>> ListAsync(Actor actor, Guid branchId, int? year, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (year is < 2000 or > 9999)
        {
            return Result<IReadOnlyList<DocumentSequence>>.Failure(Errors.Validation(("year", "COMMON.OUT_OF_RANGE")));
        }

        var branch = actor.Branches.First(b => b.Id == branchId);
        var wanted = year ?? new BusinessCalendar(clock).BusinessDateNow(branch.TimeZone).Year;
        await using var s = await db.OpenAsync(cancellationToken);
        var values = (await s.QueryAsync("SELECT doc_type, last_value FROM org.document_sequences WHERE organization_id = @o AND branch_id = @b AND year = @y",
            r => (Prefix: r.GetString(0), Value: r.GetInt32(1)), ("o", actor.OrganizationId), ("b", branchId), ("y", wanted))).ToDictionary(r => r.Prefix, r => r.Value);
        var known = DocumentTypes.All.Concat(values.Keys.Except(DocumentTypes.All.Select(t => t.Prefix)).Select(p => (Name: p, Prefix: p)));
        return Result<IReadOnlyList<DocumentSequence>>.Success([.. known.Select(t => values.TryGetValue(t.Prefix, out var value)
            ? new DocumentSequence(t.Name, t.Prefix, wanted, value, DocumentNumberService.Format(branch.Code, t.Prefix, wanted, value))
            : new DocumentSequence(t.Name, t.Prefix, wanted, 0, null))]);
    }
}
