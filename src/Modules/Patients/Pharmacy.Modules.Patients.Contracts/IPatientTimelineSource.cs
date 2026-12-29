using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>What is asked of one source for a page of the timeline.</summary>
/// <param name="PatientIds">All records of the person: the patient and everybody merged into them.</param>
/// <param name="Types">Of the types that the source has.</param>
/// <param name="BranchIds">The branches of the user; null for all of them.</param>
/// <param name="Before">Only events before this moment, or at this moment with a smaller id. Null for the newest.</param>
/// <param name="Limit">The newest events that are enough.</param>
public sealed record TimelineRequest(
    Guid OrganizationId, IReadOnlyCollection<Guid> PatientIds, IReadOnlyCollection<string> Types, IReadOnlyCollection<Guid>? BranchIds, DateTimeOffset? Before, Guid BeforeId, int Limit);

/// <summary>Something that happened with a patient, without any medical detail.</summary>
/// <param name="Id">Unique, and the same in every answer: the page after this one starts here.</param>
/// <param name="PatientId">The record it was written with, which can be a merged one.</param>
/// <param name="UserName">Null when the source has only the id.</param>
/// <param name="Reference">The number of a document.</param>
/// <param name="LinkId">The document to open.</param>
public sealed record TimelineEvent(
    Guid Id, string Type, DateTimeOffset OccurredAt, Guid PatientId, Guid? BranchId, Guid? UserId, string? UserName, string? Reference = null, string? Status = null, Guid? LinkId = null);

/// <summary>
/// Events of the patient timeline (US-07-12) that another module holds. The Patients module puts all sources in order and logs the
/// access; it may not call the other modules, so they register their part.
/// </summary>
public interface IPatientTimelineSource
{
    /// <summary>The permission that a user needs for the events of this source besides those of the timeline.</summary>
    string Permission { get; }

    /// <summary>The types of its events, of <see cref="TimelineTypes"/>.</summary>
    IReadOnlyCollection<string> Types { get; }

    /// <summary>The newest events first, ordered by moment and id, in the caller's transaction.</summary>
    Task<IReadOnlyList<TimelineEvent>> ReadAsync(DbTransaction transaction, TimelineRequest request, CancellationToken cancellationToken);
}

public static class TimelineTypes
{
    public const string Sale = "Sale";
    public const string PrescriptionRegistered = "PrescriptionRegistered";
    public const string Dispensing = "Dispensing";
}
