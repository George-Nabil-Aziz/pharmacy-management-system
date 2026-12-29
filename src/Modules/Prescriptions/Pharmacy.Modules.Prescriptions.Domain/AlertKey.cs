namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>The name of an allergy alert: one allergy of a patient with one medicine (US-08-17).</summary>
public static class AlertKey
{
    public static string Of(Guid medicineId, Guid allergyId) => $"{medicineId}:{allergyId}";

    /// <param name="key">A key made by <see cref="Of"/>.</param>
    public static (Guid MedicineId, Guid AllergyId) Parse(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var parts = key.Split(':');
        return (Guid.Parse(parts[0]), Guid.Parse(parts[1]));
    }
}
