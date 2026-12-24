using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>A new allergy: exactly one of an active ingredient and a free text (FR-07-013).</summary>
public sealed record AllergyInput(Guid? ActiveIngredientId, string? SubstanceText, string? Reaction, string? Severity, string? Source)
{
    public Result<AllergyInput> Validate()
    {
        var clean = this with { SubstanceText = Text.Clean(SubstanceText), Reaction = Text.Clean(Reaction) };
        var errors = new AllergyDetails(clean.Reaction, Severity, Source).FieldErrors();
        if ((ActiveIngredientId is null) == (clean.SubstanceText is null) || clean.SubstanceText?.Length > 200)
        {
            errors.Add((ActiveIngredientId is null ? "substanceText" : "activeIngredientId", "PATIENTS.ALLERGY_SUBSTANCE_REQUIRED"));
        }

        return errors.Count > 0 ? Result<AllergyInput>.Failure(Errors.Validation([.. errors])) : Result<AllergyInput>.Success(clean);
    }
}

/// <summary>The fields of an allergy that can be edited; another substance is another allergy.</summary>
public sealed record AllergyDetails(string? Reaction, string? Severity, string? Source)
{
    public Result<AllergyDetails> Validate()
    {
        var clean = this with { Reaction = Text.Clean(Reaction) };
        var errors = clean.FieldErrors();
        return errors.Count > 0 ? Result<AllergyDetails>.Failure(Errors.Validation([.. errors])) : Result<AllergyDetails>.Success(clean);
    }

    internal List<(string, string)> FieldErrors()
    {
        const string code = "PATIENTS.INVALID_ALLERGY_FIELD";
        var errors = new List<(string, string)>();
        if (Reaction?.Length > 500) errors.Add(("reaction", code));
        if (Severity is not ("Mild" or "Moderate" or "Severe" or "Unknown")) errors.Add(("severity", code));
        if (Source is not ("PatientReported" or "PrescriberReported" or "PharmacistObserved" or "Document")) errors.Add(("source", code));
        return errors;
    }

    internal IReadOnlyDictionary<string, object?> Fields() => new Dictionary<string, object?> { ["reaction"] = Reaction, ["severity"] = Severity, ["source"] = Source };
}

public sealed record AllergyStatusInput(string? Status, string? Reason);
