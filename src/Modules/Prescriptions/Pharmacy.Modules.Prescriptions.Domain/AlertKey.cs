namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>The name of an allergy alert: one allergy of a patient, as it is now, with one medicine (US-08-17). A changed allergy is another alert.</summary>
public static class AlertKey
{
    /// <param name="allergyChangedAt">When the allergy was last changed.</param>
    public static string Of(Guid medicineId, Guid allergyId, DateTimeOffset allergyChangedAt)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{medicineId}:{allergyId}:{(allergyChangedAt - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond}");

    /// <param name="key">A key made by <see cref="Of"/>.</param>
    public static (Guid MedicineId, Guid AllergyId, DateTimeOffset AllergyChangedAt) Parse(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var parts = key.Split(':');
        return (Guid.Parse(parts[0]), Guid.Parse(parts[1]), DateTimeOffset.UnixEpoch.AddTicks(long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) * TimeSpan.TicksPerMicrosecond));
    }
}
