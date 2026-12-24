using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <summary>Demographics of a create or update request (FR-07-001).</summary>
public sealed record PatientInput(
    string? FullName,
    string? MobilePhone,
    string? Email,
    string? AddressLine,
    DateOnly? DateOfBirth,
    int? BirthYear,
    int? ApproximateAgeYears,
    string? Gender,
    string? NationalId)
{
    /// <summary>The trimmed and normalized profile, or every field error (VR-07-001…007).</summary>
    internal Result<PatientProfile> Validate(DateOnly today)
    {
        var (name, email, address, gender) = (Text.Clean(FullName), Text.Clean(Email), Text.Clean(AddressLine), Text.Clean(Gender));
        var phone = PatientPhone.Normalize(MobilePhone);

        var errors = new List<(string, string)>();
        if (!PatientName.IsValid(name)) errors.Add(("fullName", "PATIENTS.INVALID_NAME"));
        if (phone is null) errors.Add(("mobilePhone", "PATIENTS.INVALID_PHONE"));
        if (email is not null && !EmailFormat.IsValid(email)) errors.Add(("email", "PATIENTS.INVALID_EMAIL"));
        if (address?.Length > 250) errors.Add(("addressLine", "PATIENTS.INVALID_ADDRESS"));
        if (!BirthDate.TryCreate(DateOfBirth, BirthYear, ApproximateAgeYears, today, out var birth))
        {
            errors.Add((DateOfBirth is not null ? "dateOfBirth" : BirthYear is not null ? "birthYear" : "approximateAgeYears", "PATIENTS.INVALID_BIRTH_DATE"));
        }

        if (gender is not (null or "Male" or "Female")) errors.Add(("gender", "PATIENTS.INVALID_GENDER"));

        // Never stored in this release, whatever the CollectNationalId setting says: encrypted storage comes with US-07-13.
        if (Text.Clean(NationalId) is not null) errors.Add(("nationalId", "PATIENTS.NATIONAL_ID_DISABLED"));

        return errors.Count > 0
            ? Result<PatientProfile>.Failure(Errors.Validation([.. errors]))
            : Result<PatientProfile>.Success(new PatientProfile(name!, phone!, email, address, birth, gender));
    }
}

internal sealed record PatientProfile(string FullName, string MobilePhone, string? Email, string? AddressLine, BirthDate? Birth, string? Gender)
{
    public IReadOnlyDictionary<string, object?> Fields() => new Dictionary<string, object?>
    {
        ["fullName"] = FullName,
        ["mobilePhone"] = MobilePhone,
        ["email"] = Email,
        ["addressLine"] = AddressLine,
        ["dateOfBirth"] = Birth?.Date,
        ["birthYear"] = Birth?.Year,
        ["gender"] = Gender,
    };
}
