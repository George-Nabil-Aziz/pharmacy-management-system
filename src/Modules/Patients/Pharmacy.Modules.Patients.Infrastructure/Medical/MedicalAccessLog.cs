using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>Who asks for medical data, from which branch and through which endpoint.</summary>
public sealed record MedicalAccess(Actor Actor, Guid? BranchId, string Endpoint)
{
    /// <summary><c>View</c>, <c>AllergyCheck</c>, <c>Export</c> or <c>Reveal</c>.</summary>
    public string AccessType { get; init; } = "View";
}

public sealed record AccessLogQuery(string? Category, Guid? UserId, DateTimeOffset? From, DateTimeOffset? To, string? Cursor, int? Limit);

public sealed record AccessLogEntry(Guid Id, Guid UserId, string UserName, Guid? BranchId, string? BranchName, string AccessType, IReadOnlyList<string> DataCategories, string Endpoint, string TraceId, DateTimeOffset OccurredAt);

public sealed record AccessLogPage(IReadOnlyList<AccessLogEntry> Items, string? NextCursor);

/// <summary>
/// The log of every answer that contains medical data (US-07-05, BR-G-29). An endpoint may answer with medical data only
/// after <see cref="WriteAsync"/> returned no error and its transaction was committed.
/// </summary>
public sealed partial class MedicalAccessLog(Db db, IBranchDirectory branches, TimeProvider clock, ILogger<MedicalAccessLog> logger) : IMedicalAccessLog
{
    public const string AllergyStatus = "AllergyStatus";
    public const string Allergies = "Allergies";
    public const string Conditions = "Conditions";
    public const string Notes = "Notes";
    public const string NationalId = "NationalId";
    public const string FullExport = "FullExport";
    public const string Timeline = "Timeline";

    private static readonly string[] Categories =
        [AllergyStatus, Allergies, Conditions, Notes, MedicalDataCategory.MedicationHistory, MedicalDataCategory.Prescriptions, Timeline, "Acknowledgements", NationalId, FullExport];

    private static readonly Error Unavailable = new("PATIENTS.ACCESS_LOG_UNAVAILABLE", "Medical data cannot be shown because the access could not be recorded.", ErrorKind.Unavailable);

    /// <summary>
    /// Records one access in the session's transaction. When it returns an error, answer with that error and without
    /// medical data; the transaction can no longer be used.
    /// </summary>
    public async Task<Error?> WriteAsync(DbSession s, MedicalAccess access, Guid patientId, params string[] categories)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(access);
        var actor = access.Actor;
        try
        {
            await s.ExecuteAsync("""
                INSERT INTO patients.patient_access_logs (id, organization_id, patient_id, user_id, user_name, branch_id, access_type, data_categories, endpoint, trace_id, occurred_at)
                VALUES (@id, @o, @p, @u, @name, @branch, @type, @categories, @endpoint, @trace, @now)
                """, ("id", Guid.CreateVersion7()), ("o", actor.OrganizationId), ("p", patientId), ("u", actor.UserId), ("name", actor.FullName), ("branch", access.BranchId), ("type", access.AccessType),
                ("categories", categories), ("endpoint", access.Endpoint), ("trace", actor.CorrelationId), ("now", clock.GetUtcNow()));
            await s.AuditAsync(actor, "PATIENTS.MEDICAL_DATA_READ", "Patient", patientId, after: new { sections = categories }, branchId: access.BranchId); // FR-10-007
            return null;
        }
        catch (DbException ex)
        {
            LogWriteFailed(ex, access.Endpoint);
            return Unavailable;
        }
    }

    public async Task<bool> TryRecordAsync(DbTransaction transaction, MedicalDataAccess access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        var actor = ActorOf(access.OrganizationId, access.UserId, access.UserName, access.TraceId);
        return await WriteAsync(DbSession.Join(transaction, cancellationToken), new MedicalAccess(actor, access.BranchId, access.Endpoint), access.PatientId, access.Category) is null;
    }

    /// <summary>The user another module works for. Only for the log: it has no permissions.</summary>
    internal static Actor ActorOf(Guid organizationId, Guid userId, string userName, string traceId)
    {
        var none = new HashSet<string>();
        return new Actor(userId, organizationId, Guid.Empty, userName, none, none, false, [], false, traceId);
    }

    /// <summary>Entries of one patient, newest first (FR-07-019). Reading them is itself audited.</summary>
    public async Task<Result<AccessLogPage>> ListAsync(Actor actor, Guid patientId, AccessLogQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        var limit = query.Limit ?? 50;
        long before = long.MaxValue;
        var errors = new List<(string, string)>();
        if (limit is < 1 or > 100) errors.Add(("limit", "COMMON.PAGING_INVALID"));
        if (query.Cursor is not null && !long.TryParse(query.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out before)) errors.Add(("cursor", "COMMON.PAGING_INVALID"));
        if (query.Category is not null && !Categories.Contains(query.Category)) errors.Add(("category", "COMMON.VALUE_INVALID"));
        if (query.From is { } from && (query.To ?? clock.GetUtcNow()) - from is var range && (range < TimeSpan.Zero || range > TimeSpan.FromDays(366))) errors.Add(("from", "COMMON.DATE_RANGE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<AccessLogPage>.Failure(Errors.Validation([.. errors]));
        }

        var branchNames = (await branches.ListAsync(actor.OrganizationId, ct)).ToDictionary(b => b.Id, b => b.Name);
        return await db.TransactAsync(async s =>
        {
            // Entries are never changed, so the ones of before a merge name the record that somebody opened then.
            var records = await PatientRecord.RecordsOfAsync(s, actor.OrganizationId, patientId);
            if (records.Length == 0)
            {
                return Result<AccessLogPage>.Failure(PatientRecord.NotFound);
            }

            await s.AuditAsync(actor, "PATIENTS.ACCESS_LOG_VIEWED", "Patient", records[0]);
            var rows = await s.QueryAsync("""
                SELECT seq, id, user_id, user_name, branch_id, access_type, data_categories, endpoint, trace_id, occurred_at FROM patients.patient_access_logs
                WHERE organization_id = @o AND patient_id = ANY(@p) AND seq < @before
                  AND (@category::text IS NULL OR @category = ANY (data_categories))
                  AND (@user::uuid IS NULL OR user_id = @user)
                  AND (@from::timestamptz IS NULL OR occurred_at >= @from)
                  AND (@to::timestamptz IS NULL OR occurred_at <= @to)
                ORDER BY seq DESC LIMIT @limit
                """, r => (Seq: r.Get<long>("seq"), Entry: new AccessLogEntry(r.Get<Guid>("id"), r.Get<Guid>("user_id"), r.Get<string>("user_name")!, r.Get<Guid?>("branch_id"),
                    r.Get<Guid?>("branch_id") is { } branch ? branchNames.GetValueOrDefault(branch) : null, r.Get<string>("access_type")!, r.Get<string[]>("data_categories")!,
                    r.Get<string>("endpoint")!, r.Get<string>("trace_id")!, r.Get<DateTimeOffset>("occurred_at"))),
                ("o", actor.OrganizationId), ("p", records), ("before", before), ("category", query.Category), ("user", query.UserId),
                ("from", query.From?.ToUniversalTime()), ("to", query.To?.ToUniversalTime()), ("limit", limit + 1));
            var page = rows.Take(limit).ToList();
            return Result<AccessLogPage>.Success(new AccessLogPage([.. page.Select(r => r.Entry)], rows.Count > limit ? page[^1].Seq.ToString(CultureInfo.InvariantCulture) : null));
        }, ct);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The medical access log could not be written for {Endpoint}; the request was refused.")]
    private partial void LogWriteFailed(Exception exception, string endpoint);
}
