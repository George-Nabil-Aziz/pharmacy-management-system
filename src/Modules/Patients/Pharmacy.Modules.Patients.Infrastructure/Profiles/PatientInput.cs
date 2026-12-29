using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <summary>Demographics of a create or update request (FR-07-001).</summary>
/// <param name="NationalId">Answers show it only masked, so a client that does not change it leaves it out. An empty text removes it.</param>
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
    /// <summary>Only for a creation: the user saw the patients who are like this one, and it is somebody else (US-07-14-AC2).</summary>
    public bool? ConfirmNotDuplicate { get; init; }

    /// <summary>The trimmed and normalized profile, or every field error (VR-07-001…008).</summary>
    /// <param name="collectNationalId">The setting <c>CollectNationalId</c>.</param>
    internal Result<PatientProfile> Validate(DateOnly today, bool collectNationalId)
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

        var nationalId = Domain.NationalId.Normalize(NationalId);
        if (Text.Clean(NationalId) is not null && (!collectNationalId || nationalId is null)) errors.Add(("nationalId", collectNationalId ? "PATIENTS.INVALID_NATIONAL_ID" : "PATIENTS.NATIONAL_ID_DISABLED"));

        return errors.Count > 0
            ? Result<PatientProfile>.Failure(Errors.Validation([.. errors]))
            : Result<PatientProfile>.Success(new PatientProfile(name!, phone!, email, address, birth, gender) { NationalId = collectNationalId && NationalId is not null ? new NationalIdChange(nationalId) : null });
    }
}

/// <param name="Value">14 digits, or null to remove the stored number.</param>
internal sealed record NationalIdChange(string? Value);

internal sealed record PatientProfile(string FullName, string MobilePhone, string? Email, string? AddressLine, BirthDate? Birth, string? Gender)
{
    /// <summary>Null: the stored one stays.</summary>
    public NationalIdChange? NationalId { get; init; }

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
