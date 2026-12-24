using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>
/// Prescription-only and controlled medicines (BR-G-21, BR-G-22). A line cannot name a prescription item until dispensing is
/// built (T-6.7), so such lines are always refused.
/// </summary>
internal static class PrescriptionRules
{
    /// <param name="enforced">The setting <c>EnforcePrescriptionForRxOnly</c>. It does not apply to controlled medicines (BR-06-025).</param>
    public static Error? Refusal(Cart cart, bool enforced)
    {
        var controlled = Fields(cart, i => i.Medicine.IsControlled, SalesErrors.ControlledDispenseForbidden);
        var rxOnly = enforced ? Fields(cart, i => i.Medicine is { RequiresPrescription: true, IsControlled: false }, SalesErrors.PrescriptionRequired) : [];
        return controlled.Count > 0 ? SalesErrors.ControlledDispenseForbidden with { FieldErrors = controlled.Concat(rxOnly).ToDictionary() }
            : rxOnly.Count > 0 ? SalesErrors.PrescriptionRequired with { FieldErrors = rxOnly } : null;
    }

    private static Dictionary<string, string[]> Fields(Cart cart, Func<CartItem, bool> refused, Error error)
        => cart.Items.Index().Where(i => refused(i.Item)).ToDictionary(i => $"lines[{i.Index}].medicineId", _ => new[] { error.Code });
}
