using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <param name="AmendsNoteId">The note that this one corrects.</param>
public sealed record NoteInput(string? Text, Guid? AmendsNoteId);

/// <param name="IsAmended">A later note corrects this one.</param>
public sealed record NoteView(Guid Id, string Text, Guid? AmendsNoteId, bool IsAmended, Guid AuthorId, string AuthorName, Guid? BranchId, DateTimeOffset CreatedAt);

/// <param name="Items">The newest note first; its amendments follow it.</param>
public sealed record PatientNotes(IReadOnlyList<NoteView> Items);

/// <summary>Restricted notes of pharmacists (US-07-09). They are only added; a correction is a note that amends another one.</summary>
public sealed class NoteService(MedicalRecords records, TimeProvider clock)
{
    private const string Invalid = "PATIENTS.INVALID_NOTE";

    private const string Columns = """
        SELECT n.id, n.text, n.amends_note_id, n.author_id, n.author_name, n.branch_id, n.created_at,
            EXISTS (SELECT 1 FROM patients.patient_notes a WHERE a.organization_id = n.organization_id AND a.patient_id = n.patient_id AND a.amends_note_id = n.id) AS amended
        FROM patients.patient_notes n WHERE n.organization_id = @o AND n.patient_id = @p
        """;

    public Task<Result<PatientNotes>> ListAsync(MedicalAccess access, Guid patientId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        return records.ReadAsync(access, patientId, [MedicalAccessLog.Notes], (s, person) => ReadAsync(s, access.Actor.OrganizationId, person), ct);
    }

    internal static async Task<PatientNotes> ReadAsync(DbSession s, Guid organizationId, Guid patientId)
        => new(NoteThreads.InOrder(await s.QueryAsync(Columns + " ORDER BY n.seq", Map, ("o", organizationId), ("p", patientId)), n => n.Id, n => n.AmendsNoteId));

    public async Task<Result<NoteView>> AddAsync(MedicalAccess access, Guid patientId, NoteInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        if (Text.Clean(input.Text) is not { Length: <= NoteThreads.MaxLength } text)
        {
            return Result<NoteView>.Failure(Errors.Validation(("text", Invalid)));
        }

        return await records.ChangeAsync(access, patientId, MedicalAccessLog.Notes, async (s, _) =>
        {
            var (actor, id) = (access.Actor, Guid.CreateVersion7());
            if (input.AmendsNoteId is { } original && await FindAsync(s, access, patientId, original) is null)
            {
                return Result<NoteView>.Failure(Errors.Validation(("amendsNoteId", Invalid)));
            }

            await s.ExecuteAsync("""
                INSERT INTO patients.patient_notes (id, organization_id, patient_id, text, amends_note_id, branch_id, author_id, author_name, created_at)
                VALUES (@id, @o, @p, @text, @amends, @branch, @u, @name, @now)
                """, ("id", id), ("o", actor.OrganizationId), ("p", patientId), ("text", text), ("amends", input.AmendsNoteId), ("branch", access.BranchId),
                ("u", actor.UserId), ("name", actor.FullName), ("now", clock.GetUtcNow()));
            await MedicalRecords.AuditAsync(s, access, patientId, "PatientNote", id, input.AmendsNoteId is null ? ["text"] : ["text", "amendsNoteId"]);
            return Result<NoteView>.Success((await FindAsync(s, access, patientId, id))!);
        }, ct);
    }

    private static Task<NoteView?> FindAsync(DbSession s, MedicalAccess access, Guid patientId, Guid id)
        => s.FirstAsync(Columns + " AND n.id = @id", Map, ("o", access.Actor.OrganizationId), ("p", patientId), ("id", id));

    private static NoteView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<string>("text")!, r.Get<Guid?>("amends_note_id"), r.Get<bool>("amended"), r.Get<Guid>("author_id"),
        r.Get<string>("author_name")!, r.Get<Guid?>("branch_id"), r.Get<DateTimeOffset>("created_at"));
}
