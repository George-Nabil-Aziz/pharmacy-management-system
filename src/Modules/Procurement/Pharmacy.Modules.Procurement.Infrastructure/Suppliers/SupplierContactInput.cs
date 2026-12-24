using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

/// <summary>Contact fields of an add or edit request (FR-05-007).</summary>
public sealed record SupplierContactInput(string? Name, string? JobTitle, string? Phone, string? Email, string? Notes, bool IsPrimary)
{
    public Result<SupplierContactInput> Validate()
    {
        var clean = new SupplierContactInput(Text.Clean(Name), Text.Clean(JobTitle), Text.Clean(Phone), Text.Clean(Email), Text.Clean(Notes), IsPrimary);
        var phone = SupplierPhone.Normalize(clean.Phone);

        var errors = new List<(string, string)>();
        if (clean.Name is not { Length: >= 2 and <= 100 }) errors.Add(("name", "PROCUREMENT.CONTACT_NAME_INVALID"));
        if (clean.JobTitle?.Length > 100) errors.Add(("jobTitle", "COMMON.TOO_LONG"));
        if (clean.Phone is not null && phone is null) errors.Add(("phone", "PROCUREMENT.PHONE_INVALID"));
        if (clean.Email is not null && !EmailFormat.IsValid(clean.Email)) errors.Add(("email", "PROCUREMENT.EMAIL_INVALID"));
        if (clean.Notes?.Length > 500) errors.Add(("notes", "COMMON.TOO_LONG"));

        return errors.Count > 0
            ? Result<SupplierContactInput>.Failure(Errors.Validation([.. errors]))
            : Result<SupplierContactInput>.Success(clean with { Phone = phone });
    }
}
