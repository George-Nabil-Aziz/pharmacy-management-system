using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>
/// Which lines need a prescription, and who may dispense them (BR-G-21, BR-G-22, BR-06-025). The code of the answer is the one
/// of SPEC-06; <c>errors</c> names every refused line with the more exact code of SPEC-08.
/// </summary>
internal static class PrescriptionRules
{
    public const string Dispense = "prescriptions.dispense";
    private const string DispenseControlled = "prescriptions.controlled.dispense";
    private const string Required = "PRESCRIPTIONS.PRESCRIPTION_REQUIRED";

    /// <summary>What is wrong with the cart before looking at any prescription.</summary>
    /// <param name="enforced">The setting <c>EnforcePrescriptionForRxOnly</c>. It does not apply to controlled medicines.</param>
    public static Error? Refusal(Actor actor, Cart cart, bool enforced)
    {
        var mayDispense = actor.Can(DispenseControlled) && actor.Can(Dispense);
        var controlled = Fields(cart, i => !i.Medicine.IsControlled ? null : i.PrescriptionItemId is null ? Required : mayDispense ? null : "PRESCRIPTIONS.CONTROLLED_DISPENSE_FORBIDDEN");
        var rxOnly = Fields(cart, i => enforced && i.PrescriptionItemId is null && i.Medicine is { RequiresPrescription: true, IsControlled: false } ? Required : null);
        return controlled.Count > 0 ? SalesErrors.ControlledDispenseForbidden with { FieldErrors = controlled.Concat(rxOnly).ToDictionary() }
            : cart.Items.Any(i => i.PrescriptionItemId is not null) && !actor.Can(Dispense) ? SalesErrors.DispenseNotPermitted
            : rxOnly.Count > 0 ? SalesErrors.PrescriptionRequired with { FieldErrors = rxOnly } : null;
    }

    /// <summary>Prescription-only lines without a prescription, which the setting allows. Each is audited (FR-08-035).</summary>
    public static bool IsSoldWithoutPrescription(SaleLineRow line) => line is { IsRxOnly: true, PrescriptionItemId: null };

    public static IReadOnlyList<LinkedLine> Linked(Cart cart)
        => [.. cart.Items.Index().Where(i => i.Item.PrescriptionItemId is not null).Select(i => new LinkedLine(
            i.Index, i.Item.PrescriptionItemId!.Value, i.Item.Medicine.Id, i.Item.Medicine.IsControlled, i.Item.QuantityBaseUnits, i.Item.Medicine.PackSize, i.Item.Medicine.AllowSplitPack, i.Item.RoundingReason))];

    /// <summary>The answer when a prescription does not allow its lines.</summary>
    public static Error Refusal(IReadOnlyList<RefusedLine> lines)
        => (lines[0].Code is "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING" or "PRESCRIPTIONS.ROUNDING_REASON_REQUIRED" ? SalesErrors.PrescriptionQuantityExceeded : SalesErrors.PrescriptionNotDispensable)
            with { FieldErrors = lines.ToDictionary(l => Field(l.CartLine), l => new[] { l.Code }) };

    private static Dictionary<string, string[]> Fields(Cart cart, Func<CartItem, string?> refusal)
        => cart.Items.Index().Select(i => (i.Index, Code: refusal(i.Item))).Where(i => i.Code is not null).ToDictionary(i => Field(i.Index), i => new[] { i.Code! });

    private static string Field(int line) => $"lines[{line}].prescriptionItemId";
}
