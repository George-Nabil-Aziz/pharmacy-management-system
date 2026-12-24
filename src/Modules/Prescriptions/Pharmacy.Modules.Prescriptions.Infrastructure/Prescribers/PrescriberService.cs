using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;

/// <summary><see cref="ETag"/> is part of the body because prescribers are read as a list.</summary>
public sealed record PrescriberView(Guid Id, string FullName, string? Specialty, string? ClinicName, string? Phone, string? LicenseNumber, bool IsActive, string ETag)
{
    /// <summary>Always false: the number is typed by staff and checked against no registry (BR-08-004).</summary>
    public bool LicenseVerified { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Warnings { get; init; }

    internal PrescriberInput Input() => new(FullName, Specialty, ClinicName, Phone, LicenseNumber);
}

/// <summary>Doctors who write prescriptions (US-08-02). They are deactivated, never deleted.</summary>
public sealed class PrescriberService(Db db, TimeProvider clock)
{
    public const int MaxResults = 20;
    private const string Columns = "SELECT id, full_name, specialty, clinic_name, phone, license_number, is_active, xmin::text AS etag FROM prescriptions.prescribers WHERE organization_id = @o";

    /// <summary>Finds by the beginning of the words of the name, of the phone number or of the license number.</summary>
    public async Task<Page<PrescriberView>> SearchAsync(Actor actor, string? query, bool includeInactive, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(paging);
        const string where = """
             AND (is_active OR @inactive)
             AND (@q::text IS NULL
                  OR (cardinality(@words) > 0 AND NOT EXISTS (SELECT 1 FROM unnest(@words) w WHERE strpos(' ' || normalized_name, ' ' || w) = 0))
                  OR starts_with(phone, @phone) OR starts_with(lower(license_number), lower(@q)))
            """;
        var q = Text.Clean(query);
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("inactive", includeInactive), ("q", q), ("words", SearchText.Normalize(q).Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            ("phone", Text.Clean(SearchText.CompactNumber(q))),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescribers WHERE organization_id = @o" + where, parameters);
        var items = await s.QueryAsync(Columns + where + " ORDER BY normalized_name, id LIMIT @limit OFFSET @offset", Map, [.. parameters, ("limit", paging.Size), ("offset", paging.Offset)]);
        return new Page<PrescriberView>(items, paging.Number, paging.Size, total);
    }

    public async Task<Result<PrescriberView>> CreateAsync(Actor actor, PrescriberInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        return valid.IsSuccess
            ? await db.TransactAsync(async s => Result<PrescriberView>.Success(await InsertAsync(s, actor, valid.Value!)), ct)
            : Result<PrescriberView>.Failure(valid.Error!);
    }

    /// <summary>Adds a validated prescriber in the caller's transaction. The same name and phone only give a warning.</summary>
    internal async Task<PrescriberView> InsertAsync(DbSession s, Actor actor, PrescriberInput p)
    {
        var id = Guid.CreateVersion7();
        var duplicate = await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM prescriptions.prescribers WHERE organization_id = @o AND normalized_name = @n AND phone = @phone AND is_active)",
            ("o", actor.OrganizationId), ("n", SearchText.Normalize(p.FullName)), ("phone", p.Phone));
        await SaveAsync(s, """
            INSERT INTO prescriptions.prescribers (id, organization_id, full_name, normalized_name, specialty, clinic_name, phone, license_number, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @o, @name, @normalized, @specialty, @clinic, @phone, @license, @now, @u, @now, @u)
            """, actor, id, p);
        await s.AuditAsync(actor, "PRESCRIPTIONS.PRESCRIBER_CREATED", "Prescriber", id, after: p);
        return (await FindAsync(s, actor, id))! with { Warnings = duplicate ? ["PRESCRIPTIONS.POSSIBLE_DUPLICATE_PRESCRIBER"] : null };
    }

    public Task<Result<PrescriberView>> UpdateAsync(Actor actor, Guid id, JsonObject changes, string ifMatch, CancellationToken ct)
        => ChangeAsync(actor, id, ifMatch, async (s, before) =>
        {
            var patched = PatchBody.Apply(before.Input(), changes);
            var valid = patched.IsSuccess ? patched.Value!.Validate() : patched;
            if (!valid.IsSuccess)
            {
                return valid.Error;
            }

            await SaveAsync(s, """
                UPDATE prescriptions.prescribers SET full_name = @name, normalized_name = @normalized, specialty = @specialty, clinic_name = @clinic, phone = @phone,
                    license_number = @license, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, actor, id, valid.Value!);
            var (old, changed) = AuditDiff.Of(before.Input().Fields(), valid.Value!.Fields());
            await s.AuditAsync(actor, "PRESCRIPTIONS.PRESCRIBER_UPDATED", "Prescriber", id, old, changed);
            return null;
        }, ct);

    public Task<Result<PrescriberView>> DeactivateAsync(Actor actor, Guid id, string ifMatch, CancellationToken ct)
        => ChangeAsync(actor, id, ifMatch, async (s, before) =>
        {
            if (!before.IsActive)
            {
                return PrescriptionErrors.InvalidStatus;
            }

            await s.ExecuteAsync("UPDATE prescriptions.prescribers SET is_active = false, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id",
                ("now", clock.GetUtcNow()), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PRESCRIPTIONS.PRESCRIBER_DEACTIVATED", "Prescriber", id, new { isActive = true }, new { isActive = false });
            return null;
        }, ct);

    internal static Task<PrescriberView?> FindAsync(DbSession s, Actor actor, Guid id, bool forUpdate = false)
        => s.FirstAsync(Columns + " AND id = @id" + (forUpdate ? " FOR NO KEY UPDATE" : ""), Map, ("o", actor.OrganizationId), ("id", id));

    private Task<Result<PrescriberView>> ChangeAsync(Actor actor, Guid id, string ifMatch, Func<DbSession, PrescriberView, Task<Error?>> change, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var before = await FindAsync(s, actor, id, forUpdate: true);
            var error = before is null ? PrescriptionErrors.NotFound
                : before.ETag != ifMatch ? Errors.Concurrency
                : await change(s, before);
            return error is null ? Result<PrescriberView>.Success((await FindAsync(s, actor, id))!) : Result<PrescriberView>.Failure(error);
        }, ct);

    private Task<int> SaveAsync(DbSession s, string sql, Actor actor, Guid id, PrescriberInput p)
        => s.ExecuteAsync(sql, ("id", id), ("o", actor.OrganizationId), ("name", p.FullName), ("normalized", SearchText.Normalize(p.FullName)), ("specialty", p.Specialty),
            ("clinic", p.ClinicName), ("phone", p.Phone), ("license", p.LicenseNumber), ("now", clock.GetUtcNow()), ("u", actor.UserId));

    private static PrescriberView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<string>("full_name")!, r.Get<string>("specialty"), r.Get<string>("clinic_name"),
        r.Get<string>("phone"), r.Get<string>("license_number"), r.Get<bool>("is_active"), r.ETag());
}
