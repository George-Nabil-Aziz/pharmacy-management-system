namespace Pharmacy.Modules.Patients.Domain;

/// <summary>When an allergy concerns a medicine, and what an acknowledgement of it needs (BR-07-008, BR-07-010).</summary>
public static class AllergyRules
{
    public const string OtherReason = "Other";

    /// <summary>
    /// One pair for each allergy to an ingredient of a medicine. Only the same ingredient id matches: related substances and
    /// free-text allergies never do, because the system has no source for such a judgement.
    /// </summary>
    /// <param name="allergies">Active allergies; the ingredient of a free-text allergy is null.</param>
    public static IReadOnlyList<(Guid MedicineId, Guid AllergyId)> Match(
        IEnumerable<(Guid Id, IReadOnlyCollection<Guid> Ingredients)> medicines, IReadOnlyCollection<(Guid Id, Guid? Ingredient)> allergies)
        => [.. medicines.SelectMany(m => allergies.Where(a => a.Ingredient is { } ingredient && m.Ingredients.Contains(ingredient)).Select(a => (m.Id, a.Id)))];

    public static bool IsReason(string? code) => code is "PrescriberConfirmed" or "PatientConfirmedTolerance" or "AllergyRecordIncorrect" or "PurchaseForAnotherPerson" or OtherReason;

    /// <summary>A text is needed for <see cref="OtherReason"/> and possible for every reason.</summary>
    public static bool IsReasonText(string? code, string? text) => text is null ? code != OtherReason : text.Length is >= 5 and <= 500;
}
