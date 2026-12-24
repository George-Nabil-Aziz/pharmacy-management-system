using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Domain;
using static Pharmacy.Modules.Organization.Infrastructure.ContactFields;

namespace Pharmacy.Modules.Organization.Infrastructure;

public sealed record OrganizationRequest(
    string? NameAr, string? NameEn, string? LegalName, string? TaxRegistrationNumber, string? CommercialRegistrationNumber,
    string? Governorate, string? City, string? AddressLine, string? Phone, string? Email);

public sealed record OrganizationProfile(
    Guid Id, string NameAr, string? NameEn, string? LegalName, string? TaxRegistrationNumber, string? CommercialRegistrationNumber,
    string? Governorate, string? City, string? AddressLine, string? Phone, string? Email, string Status, [property: JsonIgnore] string ETag)
{
    // The numbers are stored as entered; nobody checks them with the authorities (BR-02-019, REG-08).
    public string TaxRegistrationNumberVerificationStatus { get; } = "Unverified";

    public string CommercialRegistrationNumberVerificationStatus { get; } = "Unverified";
}

/// <summary>The organization profile (US-02-05).</summary>
public sealed class OrganizationService(Db db)
{
    private const string Select = """
        SELECT id, name, name_en, legal_name, tax_registration_number, commercial_registration_number, governorate, city, address_line, phone, email, status, xmin::text AS etag
        FROM org.organizations WHERE id = @o
        """;

    public async Task<OrganizationProfile> GetAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.FirstAsync(Select, Map, ("o", organizationId)))!;
    }

    public async Task<Result<OrganizationProfile>> UpdateAsync(Actor actor, OrganizationRequest request, string ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var r = new OrganizationRequest(Clean(request.NameAr), Clean(request.NameEn), Clean(request.LegalName), Clean(request.TaxRegistrationNumber), Clean(request.CommercialRegistrationNumber),
            Clean(request.Governorate), Clean(request.City), Clean(request.AddressLine), CleanPhone(request.Phone), Clean(request.Email));
        var errors = Check(r.NameAr, r.NameEn, r.Governorate, r.City, r.AddressLine, r.Phone).ToList();
        if (!HasLength(r.LegalName, 2, 250)) errors.Add(("legalName", "ORG.LEGAL_NAME_INVALID"));
        if (r.TaxRegistrationNumber is not null && !ProfileRules.IsTaxRegistrationNumber(r.TaxRegistrationNumber)) errors.Add(("taxRegistrationNumber", "ORG.TAX_REGISTRATION_NUMBER_INVALID"));
        if (r.CommercialRegistrationNumber is not null && !ProfileRules.IsCommercialRegistrationNumber(r.CommercialRegistrationNumber)) errors.Add(("commercialRegistrationNumber", "ORG.COMMERCIAL_REGISTRATION_INVALID"));
        if (!ProfileRules.IsEmail(r.Email)) errors.Add(("email", "ORG.EMAIL_INVALID"));
        if (errors.Count > 0)
        {
            return Result<OrganizationProfile>.Failure(Errors.Validation([.. errors]));
        }

        return await db.TransactAsync(async s =>
        {
            var before = (await s.FirstAsync(Select + " FOR NO KEY UPDATE", Map, ("o", actor.OrganizationId)))!;
            if (before.ETag != ifMatch)
            {
                return Result<OrganizationProfile>.Failure(Errors.Concurrency);
            }

            await s.ExecuteAsync("""
                UPDATE org.organizations SET name = @ar, name_en = @en, legal_name = @legal, tax_registration_number = @tax, commercial_registration_number = @commercial,
                    governorate = @governorate, city = @city, address_line = @address, phone = @phone, email = @email
                WHERE id = @o
                """, ("o", actor.OrganizationId), ("ar", r.NameAr), ("en", r.NameEn), ("legal", r.LegalName), ("tax", r.TaxRegistrationNumber), ("commercial", r.CommercialRegistrationNumber),
                ("governorate", r.Governorate), ("city", r.City), ("address", r.AddressLine), ("phone", r.Phone), ("email", r.Email));
            var after = (await s.FirstAsync(Select, Map, ("o", actor.OrganizationId)))!;
            await s.AuditAsync(actor, "ORG.ORGANIZATION_UPDATED", "Organization", actor.OrganizationId, before, after);
            return Result<OrganizationProfile>.Success(after);
        }, cancellationToken);
    }

    private static OrganizationProfile Map(Npgsql.NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.Get<string>("name_en"), r.Get<string>("legal_name"), r.Get<string>("tax_registration_number"), r.Get<string>("commercial_registration_number"),
        r.Get<string>("governorate"), r.Get<string>("city"), r.Get<string>("address_line"), r.Get<string>("phone"), r.Get<string>("email"), r.Get<string>("status")!, r.ETag());
}
