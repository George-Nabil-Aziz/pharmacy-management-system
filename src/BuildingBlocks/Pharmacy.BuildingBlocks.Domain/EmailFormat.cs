using System.Text.RegularExpressions;

namespace Pharmacy.BuildingBlocks.Domain;

public static partial class EmailFormat
{
    [GeneratedRegex(@"\A[^\s@<>,;]+@[^\s@<>,;.]+(\.[^\s@<>,;.]+)+\z")]
    private static partial Regex Pattern();

    /// <summary>One address with a full domain name, at most 254 characters.</summary>
    public static bool IsValid(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Length <= 254 && Pattern().IsMatch(email);
    }
}
