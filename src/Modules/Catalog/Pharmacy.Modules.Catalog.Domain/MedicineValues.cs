namespace Pharmacy.Modules.Catalog.Domain;

/// <summary>Prescription classification of a medicine (BR-03-011). The names are stored and sent as they are.</summary>
public static class PrescriptionClass
{
    public const string Otc = "OTC";
    public const string PrescriptionOnly = "PrescriptionOnly";
    public const string Controlled = "Controlled";

    public static IReadOnlyList<string> All { get; } = [Otc, PrescriptionOnly, Controlled];
}

public static class StorageCondition
{
    public const string RoomTemperature = "RoomTemperature";
    public const string Refrigerated = "Refrigerated2To8C";
    public const string Frozen = "Frozen";

    public static IReadOnlyList<string> All { get; } = [RoomTemperature, Refrigerated, Frozen];
}
