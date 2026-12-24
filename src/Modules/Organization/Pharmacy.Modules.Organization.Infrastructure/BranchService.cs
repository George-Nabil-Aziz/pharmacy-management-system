using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Organization.Domain;
using static Pharmacy.Modules.Organization.Infrastructure.ContactFields;

namespace Pharmacy.Modules.Organization.Infrastructure;

/// <param name="TimeZone">Optional when creating a branch: Africa/Cairo.</param>
public sealed record BranchRequest(
    string? Code, string? NameAr, string? NameEn, string? Governorate, string? City, string? AddressLine, string? Phone, string? Email,
    string? TimeZone, string? LicenseNumber, string? LicenseIssuer, DateOnly? LicenseExpiryDate);

public sealed record BranchProfile(
    Guid Id, string Code, string NameAr, string? NameEn, string? Governorate, string? City, string? AddressLine, string? Phone, string? Email,
    string TimeZone, string? LicenseNumber, string? LicenseIssuer, DateOnly? LicenseExpiryDate, string Status, [property: JsonIgnore] string ETag);

/// <summary>Branch profiles (US-02-06). A new branch has no settings rows: it inherits every value until one is set.</summary>
public sealed class BranchService(Db db, TimeProvider clock, IEnumerable<IOpenCashSessionCheck> cashSessions)
{
    private const string Select = """
        SELECT id, code, name, name_en, governorate, city, address_line, phone, email, time_zone, license_number, license_issuer, license_expiry_date, status, xmin::text AS etag
        FROM org.branches WHERE organization_id = @o
        """;

    public async Task<Page<BranchProfile>> ListAsync(Actor actor, string? status, Paging paging, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(paging);
        const string Scope = " AND (@all OR id = ANY(@ids)) AND (@status::text IS NULL OR status = @status)";
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("all", actor.AllBranches), ("ids", actor.Branches.Select(b => b.Id).ToArray()), ("status", status)];
        await using var s = await db.OpenAsync(cancellationToken);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM org.branches WHERE organization_id = @o" + Scope, parameters);
        var items = await s.QueryAsync(Select + Scope + " ORDER BY code LIMIT @limit OFFSET @offset", Map, [.. parameters, ("limit", paging.Size), ("offset", paging.Offset)]);
        return new Page<BranchProfile>(items, paging.Number, paging.Size, total);
    }

    /// <summary>The authorization check already made sure that the branch exists and is in the user's scope.</summary>
    public async Task<BranchProfile> GetAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await FindAsync(s, organizationId, branchId))!;
    }

    public async Task<Result<BranchProfile>> CreateAsync(Actor actor, BranchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var r = Normalize(request) with { TimeZone = Clean(request.TimeZone) ?? "Africa/Cairo" };
        if (Validate(r) is { } invalid)
        {
            return Result<BranchProfile>.Failure(invalid);
        }

        var id = Guid.CreateVersion7();
        return await db.TransactAsync(async s =>
        {
            if (!await SaveAsync(s, """
                INSERT INTO org.branches (id, organization_id, code, name, name_en, governorate, city, address_line, phone, email, time_zone, license_number, license_issuer, license_expiry_date, created_at)
                VALUES (@id, @o, @code, @ar, @en, @governorate, @city, @address, @phone, @email, @tz, @license, @issuer, @expiry, @now)
                """, r, ("id", id), ("o", actor.OrganizationId), ("now", clock.GetUtcNow())))
            {
                return Result<BranchProfile>.Failure(DuplicateCode);
            }

            var created = (await FindAsync(s, actor.OrganizationId, id))!;
            await s.AuditAsync(actor, "ORG.BRANCH_CREATED", "Branch", id, null, created, id);
            return Result<BranchProfile>.Success(created);
        }, cancellationToken);
    }

    public async Task<Result<BranchProfile>> UpdateAsync(Actor actor, Guid branchId, BranchRequest request, string ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var r = Normalize(request);
        if (Validate(r) is { } invalid)
        {
            return Result<BranchProfile>.Failure(invalid);
        }

        return await db.TransactAsync(async s =>
        {
            // FOR UPDATE also waits for running postings of the branch (they hold a key lock through their foreign key),
            // so the first document number cannot appear between the check and the change of the code.
            var before = (await FindAsync(s, actor.OrganizationId, branchId, " FOR UPDATE"))!;
            if (before.ETag != ifMatch)
            {
                return Result<BranchProfile>.Failure(Errors.Concurrency);
            }

            if (r.Code != before.Code && await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM org.document_sequences WHERE organization_id = @o AND branch_id = @b AND last_value > 0)", ("o", actor.OrganizationId), ("b", branchId)))
            {
                return Result<BranchProfile>.Failure(new Error("ORG.BRANCH_CODE_IMMUTABLE", "The code is part of issued document numbers and cannot be changed.", ErrorKind.Conflict));
            }

            if (r.TimeZone != before.TimeZone && await HasOpenCashSessionAsync(s, actor.OrganizationId, branchId))
            {
                return Result<BranchProfile>.Failure(new Error("ORG.TIME_ZONE_CHANGE_BLOCKED", "Close the open cash session before changing the time zone.", ErrorKind.Conflict));
            }

            if (!await SaveAsync(s, """
                UPDATE org.branches SET code = @code, name = @ar, name_en = @en, governorate = @governorate, city = @city, address_line = @address, phone = @phone, email = @email,
                    time_zone = @tz, license_number = @license, license_issuer = @issuer, license_expiry_date = @expiry
                WHERE organization_id = @o AND id = @id
                """, r, ("id", branchId), ("o", actor.OrganizationId)))
            {
                return Result<BranchProfile>.Failure(DuplicateCode);
            }

            var after = (await FindAsync(s, actor.OrganizationId, branchId))!;
            await s.AuditAsync(actor, "ORG.BRANCH_UPDATED", "Branch", branchId, before, after, branchId);
            return Result<BranchProfile>.Success(after);
        }, cancellationToken);
    }

    private static Error DuplicateCode => new("ORG.BRANCH_CODE_DUPLICATE", "Another branch already uses this code.", ErrorKind.Conflict);

    /// <summary>Codes are always stored in upper case, so the unique constraint is case-insensitive.</summary>
    private static BranchRequest Normalize(BranchRequest r) => new(
        Clean(r.Code)?.ToUpperInvariant(), Clean(r.NameAr), Clean(r.NameEn), Clean(r.Governorate), Clean(r.City), Clean(r.AddressLine), CleanPhone(r.Phone), Clean(r.Email),
        Clean(r.TimeZone), Clean(r.LicenseNumber), Clean(r.LicenseIssuer), r.LicenseExpiryDate);

    private static Error? Validate(BranchRequest r)
    {
        var errors = Check(r.NameAr, r.NameEn, r.Governorate, r.City, r.AddressLine, r.Phone).ToList();
        if (!ProfileRules.IsBranchCode(r.Code)) errors.Add(("code", "ORG.BRANCH_CODE_INVALID"));
        if (r.Email is not null && !ProfileRules.IsEmail(r.Email)) errors.Add(("email", "ORG.EMAIL_INVALID"));
        if (!ProfileRules.IsTimeZone(r.TimeZone)) errors.Add(("timeZone", "ORG.TIME_ZONE_INVALID"));
        if (r.LicenseNumber?.Length > 50) errors.Add(("licenseNumber", "ORG.LICENSE_FIELDS_INVALID"));
        if (r.LicenseIssuer?.Length > 150) errors.Add(("licenseIssuer", "ORG.LICENSE_FIELDS_INVALID"));
        return errors.Count == 0 ? null : Errors.Validation([.. errors]);
    }

    /// <summary>False when the code is taken. The constraint decides, so two simultaneous requests also get a clean answer.</summary>
    private static async Task<bool> SaveAsync(DbSession s, string sql, BranchRequest r, params (string, object?)[] keys)
    {
        try
        {
            await s.ExecuteAsync(sql, [.. keys, ("code", r.Code), ("ar", r.NameAr), ("en", r.NameEn), ("governorate", r.Governorate), ("city", r.City), ("address", r.AddressLine),
                ("phone", r.Phone), ("email", r.Email), ("tz", r.TimeZone), ("license", r.LicenseNumber), ("issuer", r.LicenseIssuer), ("expiry", r.LicenseExpiryDate)]);
            return true;
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_branches_org_code")
        {
            return false;
        }
    }

    private async Task<bool> HasOpenCashSessionAsync(DbSession s, Guid organizationId, Guid branchId)
    {
        foreach (var check in cashSessions)
        {
            if (await check.HasOpenSessionAsync(s.Transaction!, organizationId, branchId, s.Ct))
            {
                return true;
            }
        }

        return false;
    }

    private static Task<BranchProfile?> FindAsync(DbSession s, Guid organizationId, Guid branchId, string suffix = "")
        => s.FirstAsync(Select + " AND id = @id" + suffix, Map, ("o", organizationId), ("id", branchId));

    private static BranchProfile Map(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.Get<string>("name_en"), r.Get<string>("governorate"), r.Get<string>("city"), r.Get<string>("address_line"), r.Get<string>("phone"),
        r.Get<string>("email"), r.Get<string>("time_zone")!, r.Get<string>("license_number"), r.Get<string>("license_issuer"), r.Get<DateOnly?>("license_expiry_date"), r.Get<string>("status")!, r.ETag());
}
