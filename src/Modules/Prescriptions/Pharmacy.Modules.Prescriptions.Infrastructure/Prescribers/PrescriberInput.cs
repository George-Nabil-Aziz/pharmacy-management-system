using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;

public sealed record PrescriberInput(string? FullName, string? Specialty, string? ClinicName, string? Phone, string? LicenseNumber)
{
    /// <summary>The trimmed values, or every field error (VR-08-005, VR-08-006).</summary>
    /// <param name="prefix">Path of the prescriber inside a larger request.</param>
    internal Result<PrescriberInput> Validate(string prefix = "")
    {
        var clean = new PrescriberInput(Text.Clean(FullName), Text.Clean(Specialty), Text.Clean(ClinicName), Text.Clean(SearchText.CompactNumber(Phone)), Text.Clean(LicenseNumber));
        var errors = new FieldErrors();
        errors.AddIf(clean.FullName is not { Length: >= 2 }, prefix + "fullName", "PRESCRIPTIONS.PRESCRIBER_NAME_REQUIRED");
        errors.MaxLength(prefix + "fullName", clean.FullName, 150);
        errors.MaxLength(prefix + "specialty", clean.Specialty, 100);
        errors.MaxLength(prefix + "clinicName", clean.ClinicName, 150);
        errors.MaxLength(prefix + "phone", clean.Phone, 30);
        errors.MaxLength(prefix + "licenseNumber", clean.LicenseNumber, 50);
        return errors.ToError() is { } error ? Result<PrescriberInput>.Failure(error) : Result<PrescriberInput>.Success(clean);
    }

    internal IReadOnlyDictionary<string, object?> Fields() => new Dictionary<string, object?>
    {
        ["fullName"] = FullName,
        ["specialty"] = Specialty,
        ["clinicName"] = ClinicName,
        ["phone"] = Phone,
        ["licenseNumber"] = LicenseNumber,
    };
}
