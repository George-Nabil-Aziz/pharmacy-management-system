using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

/// <summary>A new prescription, with an existing prescriber or a new one that is registered with it (FR-08-006).</summary>
public sealed record PrescriptionInput(Guid? PatientId, Guid? PrescriberId, PrescriberInput? Prescriber, DateOnly? PrescriptionDate, string? Notes, IReadOnlyList<ItemInput?>? Items, int? RefillsAllowed = null)
{
    /// <summary>The trimmed values, or every field error.</summary>
    internal Result<PrescriptionInput> Validate()
    {
        var clean = this with { Notes = Text.Clean(Notes), Items = [.. (Items ?? []).Select(i => (i ?? ItemInput.Empty).Clean())] };
        var errors = new FieldErrors();
        errors.AddIf(PrescriberId is not null && Prescriber is not null, "prescriber", "PRESCRIPTIONS.PRESCRIBER_INVALID");
        clean.Header().Check(errors, prescriberIsNew: Prescriber is not null);
        for (var i = 0; i < clean.Items!.Count; i++)
        {
            clean.Items[i]!.Check(errors, $"items[{i}].");
        }

        var prescriber = Prescriber?.Validate("prescriber.");
        foreach (var (field, codes) in prescriber?.Error?.FieldErrors ?? new Dictionary<string, string[]>())
        {
            errors.AddIf(true, field, codes[0]);
        }

        return errors.ToError() is { } error ? Result<PrescriptionInput>.Failure(error) : Result<PrescriptionInput>.Success(clean with { Prescriber = prescriber?.Value });
    }

    internal HeaderInput Header() => new(PatientId, PrescriberId, PrescriptionDate, Notes, RefillsAllowed ?? 0);
}

/// <summary>The part of a prescription that can be edited after registration.</summary>
public sealed record HeaderInput(Guid? PatientId, Guid? PrescriberId, DateOnly? PrescriptionDate, string? Notes, int? RefillsAllowed = 0)
{
    private const int MaxRefills = 11;

    internal void Check(FieldErrors errors, bool prescriberIsNew = false)
    {
        errors.AddIf(PrescriberId is null && !prescriberIsNew, "prescriberId", "COMMON.REQUIRED");
        errors.AddIf(PrescriptionDate is null, "prescriptionDate", "COMMON.REQUIRED");
        errors.MaxLength("notes", Notes, 1000);
        errors.AddIf(RefillsAllowed is not (null or (>= 0 and <= MaxRefills)), "refillsAllowed", "COMMON.OUT_OF_RANGE");
    }

    internal IReadOnlyDictionary<string, object?> Fields() => new Dictionary<string, object?>
    {
        ["patientId"] = PatientId,
        ["prescriberId"] = PrescriberId,
        ["prescriptionDate"] = PrescriptionDate,
        ["notes"] = Notes,
        ["refillsAllowed"] = RefillsAllowed ?? 0,
    };
}
