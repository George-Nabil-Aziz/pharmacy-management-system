namespace Pharmacy.Modules.Sales.Domain;

public static class DiscountLimits
{
    /// <summary>The highest <c>RoleDiscountLimits</c> value of the roles; 0 for a role without a limit (BR-06-009).</summary>
    public static decimal For(IEnumerable<string> roles, IReadOnlyDictionary<string, decimal> limits)
        => roles.Select(r => limits.GetValueOrDefault(r)).DefaultIfEmpty().Max();
}
