namespace Pharmacy.Modules.Inventory.Domain;

public static class StocktakeType
{
    /// <summary>Every batch of the branch that has stock.</summary>
    public const string Full = "Full";

    /// <summary>Chosen medicines and categories.</summary>
    public const string Cycle = "Cycle";

    public static IReadOnlyList<string> All { get; } = [Full, Cycle];
}

/// <summary>SPEC-04 §8.3.</summary>
public static class StocktakeStatus
{
    public const string Draft = "Draft";
    public const string Counting = "Counting";
    public const string PendingApproval = "PendingApproval";
    public const string Posted = "Posted";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Draft, Counting, PendingApproval, Posted, Cancelled];
}

/// <summary>Why a line is left out of the count (SPEC-04 §8.4). It changes no stock.</summary>
public static class StocktakeExclusion
{
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = ["NotAccessible", "CountedInOtherStocktake", Other];
}
