using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <summary>An existing patient who may be the new one. Enough to recognize a person, and nothing more (US-07-14-AC1).</summary>
/// <param name="Status">An inactive one must be reactivated before it can be used.</param>
public sealed record DuplicateCandidate(Guid Id, string PatientCode, string FullName, string MaskedPhone, int? AgeYears, string Status);

/// <param name="MatchReasons"><c>SamePhone</c>, <c>SameNameAndBirthYear</c> or both.</param>
public sealed record DuplicatePair(PatientListItem First, PatientListItem Second, IReadOnlyList<string> MatchReasons);

/// <summary>
/// Patients who may be the same person (US-07-14, FR-07-035): the same phone, or the same normalized name and year of birth. It only
/// warns, because a family shares a phone (BR-07-002).
/// </summary>
public sealed class PatientDuplicates(Db db, TimeProvider clock)
{
    private const int MaxCandidates = 10;
    private const string YearOfBirth = "COALESCE(extract(year FROM {0}.date_of_birth)::integer, {0}.birth_year)";

    private static readonly string YearOfA = YearOfBirth.Replace("{0}", "a", StringComparison.Ordinal);
    private static readonly string YearOfB = YearOfBirth.Replace("{0}", "b", StringComparison.Ordinal);

    /// <summary>The refusal of a creation, or null when nobody is like the new patient.</summary>
    internal static async Task<Error?> FindAsync(DbSession s, Guid organizationId, PatientProfile profile, DateOnly today)
    {
        (string, object?)[] parameters = [("o", organizationId), ("phone", profile.MobilePhone), ("name", SearchText.Normalize(profile.FullName)), ("year", profile.Birth?.Date?.Year ?? profile.Birth?.Year)];

        // The old phone or name of somebody who was merged means the patient who remains (US-07-15).
        var merged = await s.QueryAsync($"""
            SELECT DISTINCT a.merged_into_patient_id FROM patients.patients a
            WHERE a.organization_id = @o AND a.merged_into_patient_id IS NOT NULL AND (a.mobile_phone_e164 = @phone OR (a.name_normalized = @name AND {YearOfA} = @year::integer))
            """, r => r.GetGuid(0), parameters);
        var found = await s.QueryAsync($"""
            SELECT a.id, a.patient_code, a.full_name, a.mobile_phone_e164, a.date_of_birth, a.birth_year, a.status FROM patients.patients a
            WHERE a.organization_id = @o AND a.status IN ('Active', 'Inactive') AND (a.mobile_phone_e164 = @phone OR (a.name_normalized = @name AND {YearOfA} = @year::integer) OR a.id = ANY(@merged))
            ORDER BY (a.mobile_phone_e164 = @phone)::integer + (a.name_normalized = @name)::integer DESC, a.id DESC LIMIT @limit
            """, r => new DuplicateCandidate(r.GetGuid(0), r.GetString(1), r.GetString(2), PatientPhone.Mask(r.GetString(3)), BirthDate.FromStored(r.Get<DateOnly?>("date_of_birth"), r.Get<short?>("birth_year"))?.AgeOn(today), r.GetString(6)),
            [.. parameters, ("merged", merged.ToArray()), ("limit", MaxCandidates)]);
        return found.Count == 0 ? null
            : Warning with { Extensions = new Dictionary<string, object?> { ["candidates"] = found } };
    }

    private static readonly Error Warning = new("PATIENTS.POSSIBLE_DUPLICATE", "A patient like this one already exists.", ErrorKind.Conflict);

    /// <summary>The warning without telling who it is, for a user who asked too often. It can be confirmed like any other.</summary>
    internal static readonly Error Hidden = Warning with { Extensions = new Dictionary<string, object?> { ["candidates"] = Array.Empty<DuplicateCandidate>(), ["candidatesHidden"] = true } };

    /// <summary>All pairs of the organization, each once; the ones with both reasons first (US-07-14-AC4).</summary>
    public async Task<Page<DuplicatePair>> ListAsync(Actor actor, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(paging);
        // Two joins and not one with OR, so that each can use its index. UNION removes the pairs that both of them find.
        const string both = "SELECT a.id AS first, b.id AS second FROM patients.patients a JOIN patients.patients b ON b.organization_id = a.organization_id AND b.id < a.id AND b.status IN ('Active', 'Inactive') AND ";
        const string of = " WHERE a.organization_id = @o AND a.status IN ('Active', 'Inactive')";
        var pairs = $"({both} b.mobile_phone_e164 = a.mobile_phone_e164 {of} UNION {both} b.name_normalized = a.name_normalized AND {YearOfB} = {YearOfA} {of}) pairs";
        var today = PatientService.Today(actor, clock);
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>($"SELECT count(*) FROM {pairs}", ("o", actor.OrganizationId));
        var items = await s.QueryAsync($"""
            SELECT a.id, a.patient_code, a.full_name, a.mobile_phone_e164, a.date_of_birth, a.birth_year, a.status, b.id, b.patient_code, b.full_name, b.mobile_phone_e164, b.date_of_birth, b.birth_year, b.status, m.phone, m.name
            FROM {pairs} JOIN patients.patients a ON a.organization_id = @o AND a.id = first JOIN patients.patients b ON b.organization_id = @o AND b.id = second
            CROSS JOIN LATERAL (SELECT a.mobile_phone_e164 = b.mobile_phone_e164 AS phone, COALESCE(a.name_normalized = b.name_normalized AND {YearOfA} = {YearOfB}, false) AS name) m
            ORDER BY m.phone AND m.name DESC, first DESC, second DESC LIMIT @limit OFFSET @offset
            """, r => new DuplicatePair(Item(r, 0, today), Item(r, 7, today), [.. new[] { r.GetBoolean(14) ? "SamePhone" : null, r.GetBoolean(15) ? "SameNameAndBirthYear" : null }.OfType<string>()]),
            ("o", actor.OrganizationId), ("limit", paging.Size), ("offset", paging.Offset));
        return new Page<DuplicatePair>(items, paging.Number, paging.Size, total);
    }

    private static PatientListItem Item(Npgsql.NpgsqlDataReader r, int at, DateOnly today)
    {
        var birth = BirthDate.FromStored(r.IsDBNull(at + 4) ? null : r.GetFieldValue<DateOnly>(at + 4), r.IsDBNull(at + 5) ? null : r.GetInt16(at + 5));
        return new PatientListItem(r.GetGuid(at), r.GetString(at + 1), r.GetString(at + 2), PatientPhone.Mask(r.GetString(at + 3)), birth?.AgeOn(today), r.GetString(at + 6));
    }
}
