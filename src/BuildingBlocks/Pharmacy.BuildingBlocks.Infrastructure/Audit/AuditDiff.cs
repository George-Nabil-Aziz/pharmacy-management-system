namespace Pharmacy.BuildingBlocks.Infrastructure.Audit;

/// <summary>The fields that an update changes, for the audit entry (FR-10-003).</summary>
public static class AuditDiff
{
    public static (Dictionary<string, object?> Before, Dictionary<string, object?> After) Of(IReadOnlyDictionary<string, object?> before, IReadOnlyDictionary<string, object?> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var changed = after.Where(f => !Equals(before[f.Key], f.Value)).ToDictionary(f => f.Key, f => f.Value);
        return (changed.Keys.ToDictionary(k => k, k => before[k]), changed);
    }
}
