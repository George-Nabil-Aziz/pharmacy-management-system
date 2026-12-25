using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

public sealed record ItemInput(
    Guid? MedicineId,
    string? FreeTextMedicineName,
    string? Dosage,
    string? Frequency,
    int? DurationDays,
    string? Route,
    string? Instructions,
    int? PrescribedQuantity,
    string? PrescribedUnit)
{
    /// <summary>Stands for a null in a list, so that it is refused with field errors.</summary>
    internal static readonly ItemInput Empty = new(null, null, null, null, null, null, null, null, null);

    private static readonly string[] Routes = ["Oral", "Topical", "Injection", "Inhalation", "Ophthalmic", "Otic", "Nasal", "Rectal", "Vaginal", "Other"];

    internal ItemInput Clean() => this with
    {
        FreeTextMedicineName = Text.Clean(FreeTextMedicineName),
        Dosage = Text.Clean(Dosage),
        Frequency = Text.Clean(Frequency),
        Route = Text.Clean(Route),
        Instructions = Text.Clean(Instructions),
    };

    /// <summary>Checks the cleaned values (VR-08-013, 015…017).</summary>
    /// <param name="prefix">Path of the item inside a larger request.</param>
    internal void Check(FieldErrors errors, string prefix = "")
    {
        errors.AddIf((MedicineId is null) == (FreeTextMedicineName is null), prefix + "medicineId", "PRESCRIPTIONS.ITEM_MEDICINE_XOR_TEXT");
        errors.AddIf(FreeTextMedicineName is { Length: < 2 or > 200 }, prefix + "freeTextMedicineName", "PRESCRIPTIONS.FIELD_TOO_LONG");
        errors.MaxLength(prefix + "dosage", Dosage, 100);
        errors.MaxLength(prefix + "frequency", Frequency, 100);
        errors.AddIf(DurationDays is < 1 or > 365, prefix + "durationDays", "PRESCRIPTIONS.QUANTITY_INVALID");
        errors.AddIf(Route is not null && !Routes.Contains(Route), prefix + "route", "PRESCRIPTIONS.ROUTE_INVALID");
        errors.MaxLength(prefix + "instructions", Instructions, 500);
        errors.AddIf(!ItemQuantity.IsValid(PrescribedQuantity), prefix + "prescribedQuantity", "PRESCRIPTIONS.QUANTITY_INVALID");
        errors.AddIf(!ItemQuantity.IsValidUnit(PrescribedUnit), prefix + "prescribedUnit", "PRESCRIPTIONS.QUANTITY_INVALID");
    }

    internal IReadOnlyDictionary<string, object?> Fields() => new Dictionary<string, object?>
    {
        ["medicineId"] = MedicineId,
        ["freeTextMedicineName"] = FreeTextMedicineName,
        ["dosage"] = Dosage,
        ["frequency"] = Frequency,
        ["durationDays"] = DurationDays,
        ["route"] = Route,
        ["instructions"] = Instructions,
        ["prescribedQuantity"] = PrescribedQuantity,
        ["prescribedUnit"] = PrescribedUnit,
    };
}
