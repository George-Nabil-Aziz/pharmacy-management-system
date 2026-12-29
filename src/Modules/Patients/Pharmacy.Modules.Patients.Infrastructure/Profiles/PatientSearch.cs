using System.Threading.RateLimiting;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

public sealed record PatientSearchQuery(string? Q, string? Phone, string? Code, bool IncludeInactive);

/// <summary>What a list may show (FR-07-009): no contact details, date of birth or medical data.</summary>
public sealed record PatientListItem(Guid Id, string PatientCode, string FullName, string MaskedPhone, int? AgeYears, string Status);

/// <summary>Patient search by name, phone and code (US-07-02).</summary>
public sealed class PatientSearch(Db db, TimeProvider clock) : IDisposable
{
    public const int SearchesPerMinute = 60;

    private const int MaxLength = 150; // of a name

    private static readonly Error RateLimited = new("COMMON.RATE_LIMITED", "Too many searches. Please wait a minute.", ErrorKind.TooManyRequests);

    // Makes collecting patients by trying phone endings slow (SPEC-07 §17). In memory: there is one server (ADR-011).
    private readonly PartitionedRateLimiter<Guid> _limiter = PartitionedRateLimiter.Create<Guid, Guid>(userId =>
        RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions { PermitLimit = SearchesPerMinute, Window = TimeSpan.FromMinutes(1) }));

    /// <summary>Counts a warning about a possible duplicate as a search, because it also tells who has a phone number. False: the limit is reached.</summary>
    internal bool TryCount(Actor actor)
    {
        using var permit = _limiter.AttemptAcquire(actor.UserId);
        return permit.IsAcquired;
    }

    public async Task<Result<Page<PatientListItem>>> FindAsync(Actor actor, PatientSearchQuery query, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(paging);
        using var permit = _limiter.AttemptAcquire(actor.UserId);
        if (!permit.IsAcquired)
        {
            return Result<Page<PatientListItem>>.Failure(RateLimited);
        }

        var (q, phone, code) = (Text.Clean(query.Q), Text.Clean(query.Phone), Text.Clean(query.Code));
        var words = PatientName.SearchWords(q);
        var fullPhone = PatientPhone.Normalize(phone);
        var phoneEnd = fullPhone is null ? PatientPhone.Suffix(phone) : null;

        var invalid = new List<(string, string)>();
        if (q?.Length > MaxLength) invalid.Add(("q", "COMMON.TOO_LONG"));
        else if (q is not null && words.Count == 0 || (q ?? phone ?? code) is null) invalid.Add(("q", "PATIENTS.SEARCH_TERM_TOO_SHORT"));
        if (phone is not null && fullPhone is null && phoneEnd is null) invalid.Add(("phone", "PATIENTS.SEARCH_TERM_TOO_SHORT"));
        if (invalid.Count > 0)
        {
            return Result<Page<PatientListItem>>.Failure(Errors.Validation([.. invalid]));
        }

        const string found = """
            ((@words::text IS NULL OR array_to_tsvector(string_to_array(name_normalized, ' ')) @@ @words::text::tsquery)
              AND (@phone::text IS NULL OR mobile_phone_e164 = @phone)
              AND (@phoneEnd::text IS NULL OR reverse(mobile_phone_e164) LIKE reverse(@phoneEnd::text) || '%')
              AND (@code::text IS NULL OR patient_code = @code))
            """;
        // Every word must be the beginning of some word of the name. The words hold only letters and digits, so quoting them is safe.
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("inactive", query.IncludeInactive), ("words", words.Count == 0 ? null : string.Join(" & ", words.Select(w => $"'{w}':*"))),
            ("phone", fullPhone), ("phoneEnd", phoneEnd), ("code", code?.ToUpperInvariant()),
        ];

        var today = PatientService.Today(actor, clock);
        await using var s = await db.OpenAsync(ct);

        // The name, phone and code of a merged record find the patient who remains (US-07-15): people have the old code on a card, and
        // without this they would be registered once more. There are few merged records, so they are looked up first and the usual search stays as fast.
        var merged = await s.QueryAsync($"SELECT DISTINCT merged_into_patient_id FROM patients.patients WHERE organization_id = @o AND merged_into_patient_id IS NOT NULL AND {found}", r => r.GetGuid(0), parameters);
        var where = $" FROM patients.patients WHERE organization_id = @o AND (status = 'Active' OR (@inactive AND status = 'Inactive')) AND ({found}{(merged.Count > 0 ? " OR id = ANY(@merged)" : "")})";
        parameters = [.. parameters, ("merged", merged.ToArray())];
        var total = await s.ScalarAsync<long>("SELECT count(*)" + where, parameters);
        var items = await s.QueryAsync($"SELECT id, patient_code, full_name, mobile_phone_e164, date_of_birth, birth_year, status {where} ORDER BY name_normalized, id LIMIT @limit OFFSET @offset",
            r => new PatientListItem(r.Get<Guid>("id"), r.Get<string>("patient_code")!, r.Get<string>("full_name")!, PatientPhone.Mask(r.Get<string>("mobile_phone_e164")!),
                BirthDate.FromStored(r.Get<DateOnly?>("date_of_birth"), r.Get<short?>("birth_year"))?.AgeOn(today), r.Get<string>("status")!),
            [.. parameters, ("limit", paging.Size), ("offset", paging.Offset)]);
        return Result<Page<PatientListItem>>.Success(new Page<PatientListItem>(items, paging.Number, paging.Size, total));
    }

    public void Dispose() => _limiter.Dispose();
}
