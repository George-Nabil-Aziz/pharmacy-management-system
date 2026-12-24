using System.Text.RegularExpressions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

/// <summary>Supplier fields of a create or update request (FR-05-001).</summary>
public sealed partial record SupplierInput(
    string? Code,
    string? NameAr,
    string? NameEn,
    string? TaxRegistrationNumber,
    string? CommercialRegistrationNumber,
    int? PaymentTermsDays,
    decimal? CreditLimit,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes)
{
    [GeneratedRegex(@"\A[A-Za-z0-9-]{1,20}\z")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"\A[0-9]{9}\z")]
    private static partial Regex TaxNumberPattern();

    /// <summary>The input trimmed and normalized, or every field error (VR-05-001…006).</summary>
    public Result<SupplierInput> Validate()
    {
        var clean = new SupplierInput(
            Text.Clean(Code), Text.Clean(NameAr), Text.Clean(NameEn), Text.Clean(SearchText.CompactNumber(TaxRegistrationNumber)),
            Text.Clean(CommercialRegistrationNumber), PaymentTermsDays ?? 0, CreditLimit, Text.Clean(Phone), Text.Clean(Email), Text.Clean(Address), Text.Clean(Notes));
        var phone = SupplierPhone.Normalize(clean.Phone);

        var errors = new List<(string, string)>();
        void Check(bool ok, string field, string code)
        {
            if (!ok) errors.Add((field, code));
        }

        Check(clean.Code is null || CodePattern().IsMatch(clean.Code), "code", "PROCUREMENT.SUPPLIER_CODE_INVALID");
        Check((clean.NameAr ?? clean.NameEn) is not null && clean.NameAr is null or { Length: >= 2 and <= 200 }, "nameAr", "PROCUREMENT.SUPPLIER_NAME_REQUIRED");
        Check((clean.NameAr ?? clean.NameEn) is not null && clean.NameEn is null or { Length: >= 2 and <= 200 }, "nameEn", "PROCUREMENT.SUPPLIER_NAME_REQUIRED");
        Check(clean.TaxRegistrationNumber is null || TaxNumberPattern().IsMatch(clean.TaxRegistrationNumber), "taxRegistrationNumber", "PROCUREMENT.SUPPLIER_TAX_NUMBER_INVALID");
        Check(clean.PaymentTermsDays is >= 0 and <= 365, "paymentTermsDays", "PROCUREMENT.SUPPLIER_TERMS_INVALID");
        Check(clean.CreditLimit is null || (clean.CreditLimit is >= 0 and < 1e17m && decimal.Round(clean.CreditLimit.Value, 2) == clean.CreditLimit), "creditLimit", "PROCUREMENT.SUPPLIER_TERMS_INVALID");
        Check(clean.Phone is null || phone is not null, "phone", "PROCUREMENT.PHONE_INVALID");
        Check(clean.Email is null || EmailFormat.IsValid(clean.Email), "email", "PROCUREMENT.EMAIL_INVALID");
        Check(clean.CommercialRegistrationNumber is null or { Length: <= 50 }, "commercialRegistrationNumber", "COMMON.TOO_LONG");
        Check(clean.Address is null or { Length: <= 500 }, "address", "COMMON.TOO_LONG");
        Check(clean.Notes is null or { Length: <= 1000 }, "notes", "COMMON.TOO_LONG");

        return errors.Count > 0
            ? Result<SupplierInput>.Failure(BuildingBlocks.Web.Errors.Validation([.. errors]))
            : Result<SupplierInput>.Success(clean with { Phone = phone });
    }
}

internal static class Text
{
    /// <summary>Trimmed text; empty becomes null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
