namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>How long a prescription is valid (BR-08-003). All dates are business dates of the branch.</summary>
public static class Validity
{
    /// <summary>The last day on which the prescription is valid.</summary>
    public static DateOnly ExpiresOn(DateOnly prescriptionDate, int validityDays) => prescriptionDate.AddDays(validityDays);

    public static bool IsExpired(DateOnly expiresOn, DateOnly businessDate) => expiresOn < businessDate;
}
