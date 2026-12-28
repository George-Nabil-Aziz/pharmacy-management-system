namespace Pharmacy.Modules.Sales.Domain;

public static class DiscountLimits
{
    /// <summary>The highest <c>RoleDiscountLimits</c> value of the roles; 0 for a role without a limit (BR-06-009).</summary>
    /// <param name="customRolePercent">The highest limit of the user's custom roles, which have their own (US-01-09).</param>
    public static decimal For(IEnumerable<string> roles, IReadOnlyDictionary<string, decimal> limits, decimal customRolePercent = 0)
        => roles.Select(r => limits.GetValueOrDefault(r)).Append(customRolePercent).Max();
}
