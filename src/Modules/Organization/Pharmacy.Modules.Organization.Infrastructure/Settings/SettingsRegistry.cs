using System.Text.Json;

namespace Pharmacy.Modules.Organization.Infrastructure.Settings;

/// <summary>
/// The code-defined settings registry (FR-10-037, SPEC-10 §8.4). Each owning module adds its keys here with the
/// default and constraints from its specification; writes with unknown keys or invalid values are rejected.
/// </summary>
public static class SettingsRegistry
{
    public static IReadOnlyDictionary<string, SettingDefinition> All { get; } = new[]
    {
        // SPEC-10: localization and formats
        new SettingDefinition("Currency", SettingScope.Organization, SettingType.Text, J("EGP"), MaxLength: 3),
        new SettingDefinition("DefaultLanguage", SettingScope.Organization, SettingType.Enum, J("ar"), Values: ["ar", "en"]),
        new SettingDefinition("DigitStyle", SettingScope.Organization, SettingType.Enum, J("Latn"), Values: ["Latn", "Arab"]),
        new SettingDefinition("DateFormat", SettingScope.Organization, SettingType.Enum, J("dd/MM/yyyy"), Values: ["dd/MM/yyyy", "yyyy-MM-dd"]),
        new SettingDefinition("TimeFormat", SettingScope.Organization, SettingType.Enum, J("H12"), Values: ["H12", "H24"]),
        new SettingDefinition("MedicineNameDisplay", SettingScope.Organization, SettingType.Enum, J("EnglishPrimary"), Values: ["EnglishPrimary", "UiLanguagePrimary"]),

        // SPEC-08 / SPEC-06: dispensing, returns and tax (regulatory defaults REG-01, REG-06, REG-11)
        new SettingDefinition("EnforcePrescriptionForRxOnly", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("AllowDirectRestockOnReturn", SettingScope.Organization, SettingType.Boolean, J(false)),
        new SettingDefinition("ReturnWindowDays", SettingScope.Organization, SettingType.WholeNumber, J(14), Min: 0, Max: 365),
        new SettingDefinition("PricesIncludeTax", SettingScope.Organization, SettingType.Boolean, J(true)),

        // SPEC-07: patients
        new SettingDefinition("RequireConsentForMedicalData", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("AllergyAlertMode", SettingScope.Organization, SettingType.Enum, J("Warn"), Values: ["Warn", "Block"]),
        new SettingDefinition("CollectNationalId", SettingScope.Organization, SettingType.Boolean, J(false)),

        // SPEC-10: notifications
        new SettingDefinition("CashVarianceNotificationThreshold", SettingScope.OrgWithBranchOverride, SettingType.Number, J(50.00m), Min: 0, Max: 100000),
        new SettingDefinition("LowStockNotificationsEnabled", SettingScope.Branch, SettingType.Boolean, J(true)),
        new SettingDefinition("ExpiryNotificationsEnabled", SettingScope.Branch, SettingType.Boolean, J(true)),

        // SPEC-02 / SPEC-04: branch operation
        new SettingDefinition("TimeZone", SettingScope.Branch, SettingType.Text, J("Africa/Cairo"), MaxLength: 64),
        new SettingDefinition("NearExpiryThresholdDays", SettingScope.OrgWithBranchOverride, SettingType.WholeNumber, J(90), Min: 1, Max: 730),
        new SettingDefinition("DoNotSellWindowDays", SettingScope.OrgWithBranchOverride, SettingType.WholeNumber, J(0), Min: 0, Max: 365),
        new SettingDefinition("AdjustmentApprovalThresholdAmount", SettingScope.OrgWithBranchOverride, SettingType.Number, J(1000.00m), Min: 0),

        // SPEC-03: catalog prices
        new SettingDefinition("AllowBranchPriceOverride", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("PriceChangeConfirmThresholdPercent", SettingScope.Organization, SettingType.WholeNumber, J(20), Min: 1, Max: 1000),
    }.ToDictionary(d => d.Key, StringComparer.Ordinal);

    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
}
