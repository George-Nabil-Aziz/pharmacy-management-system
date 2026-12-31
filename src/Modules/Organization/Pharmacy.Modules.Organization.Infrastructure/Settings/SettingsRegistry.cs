using System.Text.Json;

namespace Pharmacy.Modules.Organization.Infrastructure.Settings;

/// <summary>
/// The code-defined settings registry (FR-10-037, SPEC-10 §8.4). Each owning module adds its keys here with the
/// default and constraints from its specification; writes with unknown keys or invalid values are rejected. A key that
/// another module reads is also added to <c>PharmacySettings</c> in the Contracts project.
/// The time zone is not a setting: it belongs to the branch profile, which protects its changes (US-02-06-AC4).
/// </summary>
public static class SettingsRegistry
{
    public static IReadOnlyDictionary<string, SettingDefinition> All { get; } = new[]
    {
        // SPEC-10: localization and formats. EGP is the only supported currency, so it cannot be changed (SPEC-02 §8.4).
        new SettingDefinition("Currency", SettingScope.Organization, SettingType.Enum, J("EGP"), Values: ["EGP"]),
        new SettingDefinition("DefaultLanguage", SettingScope.Organization, SettingType.Enum, J("ar"), Values: ["ar", "en"]),
        new SettingDefinition("DigitStyle", SettingScope.Organization, SettingType.Enum, J("Latn"), Values: ["Latn", "Arab"]),
        new SettingDefinition("DateFormat", SettingScope.Organization, SettingType.Enum, J("dd/MM/yyyy"), Values: ["dd/MM/yyyy", "yyyy-MM-dd"]),
        new SettingDefinition("TimeFormat", SettingScope.Organization, SettingType.Enum, J("H12"), Values: ["H12", "H24"]),
        new SettingDefinition("MedicineNameDisplay", SettingScope.Organization, SettingType.Enum, J("EnglishPrimary"), Values: ["EnglishPrimary", "UiLanguagePrimary"]),

        // SPEC-01: sign-in
        new SettingDefinition("RequireMfaForOwnerAndManager", SettingScope.Organization, SettingType.Boolean, J(false)),

        // SPEC-09: reports
        new SettingDefinition("ReportWeekStartDay", SettingScope.Organization, SettingType.Enum, J("Saturday"), Values: ["Saturday", "Sunday"]),
        new SettingDefinition("ExpenseBackdateDays", SettingScope.Organization, SettingType.WholeNumber, J(31), Min: 0, Max: 366),
        new SettingDefinition("ExpenseApprovalThreshold", SettingScope.Organization, SettingType.Money, J<string?>(null), Min: 0, Optional: true),

        // SPEC-06: sales, returns and tax (regulatory defaults REG-01, REG-06, REG-11)
        new SettingDefinition("PricesIncludeTax", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("RoleDiscountLimits", SettingScope.Organization, SettingType.PercentPerRole,
            J(new Dictionary<string, int> { ["OWNER"] = 100, ["MANAGER"] = 20, ["PHARMACIST"] = 10, ["CASHIER"] = 5, ["ACCOUNTANT"] = 0, ["INVENTORY"] = 0 }), Min: 0, Max: 100),
        new SettingDefinition("ManagerOverrideTtlSeconds", SettingScope.Organization, SettingType.WholeNumber, J(120), Min: 30, Max: 600),
        new SettingDefinition("ReturnWindowDays", SettingScope.Organization, SettingType.WholeNumber, J(14), Min: 0, Max: 365),
        new SettingDefinition("AllowDirectRestockOnReturn", SettingScope.Organization, SettingType.Boolean, J(false)),
        new SettingDefinition("ReturnApprovalThresholdAmount", SettingScope.Branch, SettingType.Money, J("1000.00"), Min: 0),
        new SettingDefinition("CashVarianceTolerance", SettingScope.Branch, SettingType.Money, J("5.00"), Min: 0),
        new SettingDefinition("AutoPrintReceipt", SettingScope.Branch, SettingType.Boolean, J(true)),
        new SettingDefinition("DefaultReceiptFormat", SettingScope.Branch, SettingType.Enum, J("Thermal80mm"), Values: ["Thermal80mm", "A4"]),
        new SettingDefinition("ReceiptLanguage", SettingScope.Branch, SettingType.Enum, J("ar"), Values: ["ar", "en"]),
        new SettingDefinition("ReceiptFooterAr", SettingScope.Branch, SettingType.Text, J(""), MaxLength: 500),
        new SettingDefinition("ReceiptFooterEn", SettingScope.Branch, SettingType.Text, J(""), MaxLength: 500),

        // SPEC-05: purchasing
        new SettingDefinition("AllowReceiptWithoutPurchaseOrder", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("MinRemainingShelfLifeDaysOnReceipt", SettingScope.Branch, SettingType.WholeNumber, J(180), Min: 0, Max: 1095),
        new SettingDefinition("PurchaseOrderApprovalThreshold", SettingScope.Branch, SettingType.Money, J("0.00"), Min: 0),
        new SettingDefinition("SupplierCreditLimitMode", SettingScope.Organization, SettingType.Enum, J("Warn"), Values: ["Warn", "Block"]),
        new SettingDefinition("OverReceiptTolerancePercent", SettingScope.Organization, SettingType.Percent, J("0.00"), Min: 0, Max: 20),
        new SettingDefinition("InvoicePriceTolerancePercent", SettingScope.Organization, SettingType.Percent, J("2.00"), Min: 0, Max: 20),
        new SettingDefinition("InvoiceTotalToleranceAmount", SettingScope.Organization, SettingType.Money, J("1.00"), Min: 0, Max: 100),

        // SPEC-08: prescriptions
        new SettingDefinition("EnforcePrescriptionForRxOnly", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("PrescriptionValidityDays", SettingScope.Organization, SettingType.WholeNumber, J(30), Min: 1, Max: 365),
        new SettingDefinition("PrescriptionAttachmentMaxSizeMb", SettingScope.Organization, SettingType.WholeNumber, J(10), Min: 1, Max: 20),
        new SettingDefinition("PrescriptionAttachmentMaxCount", SettingScope.Organization, SettingType.WholeNumber, J(10), Min: 1, Max: 20),
        new SettingDefinition("RequireAttachmentForVerification", SettingScope.Organization, SettingType.Boolean, J(false)),
        new SettingDefinition("AllowGenericSubstitution", SettingScope.Organization, SettingType.Boolean, J(false)), // REG-08
        new SettingDefinition("RequireConsentForSubstitution", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("AllowPrescriptionRefills", SettingScope.Organization, SettingType.Boolean, J(false)), // REG-01

        // SPEC-07: patients
        new SettingDefinition("RequireConsentForMedicalData", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("AllergyAlertMode", SettingScope.Organization, SettingType.Enum, J("Warn"), Values: ["Warn", "Block"]),
        new SettingDefinition("CollectNationalId", SettingScope.Organization, SettingType.Boolean, J(false)),

        // SPEC-10: notifications
        new SettingDefinition("CashVarianceNotificationThreshold", SettingScope.OrgWithBranchOverride, SettingType.Money, J("0.00"), Min: 0, Max: 100000),
        new SettingDefinition("LowStockNotificationsEnabled", SettingScope.Branch, SettingType.Boolean, J(true)),
        new SettingDefinition("ExpiryNotificationsEnabled", SettingScope.Branch, SettingType.Boolean, J(true)),

        new SettingDefinition("EmailNotificationsEnabled", SettingScope.Organization, SettingType.Boolean, J(false)),
        new SettingDefinition("DigestLocalTime", SettingScope.OrgWithBranchOverride, SettingType.Time, J("08:00"), MinuteStep: 15),

        // SPEC-10: suspicious activity
        new SettingDefinition("SuspiciousVoidsPerCashierPerDay", SettingScope.Organization, SettingType.WholeNumber, J(3), Min: 1, Max: 100),
        new SettingDefinition("SuspiciousDiscountOverridesPerDay", SettingScope.Organization, SettingType.WholeNumber, J(5), Min: 1, Max: 100),
        new SettingDefinition(AfterHoursStart, SettingScope.OrgWithBranchOverride, SettingType.Time, J("23:00")),
        new SettingDefinition(AfterHoursEnd, SettingScope.OrgWithBranchOverride, SettingType.Time, J("07:00")),

        // SPEC-03: catalog prices
        new SettingDefinition("AllowBranchPriceOverride", SettingScope.Organization, SettingType.Boolean, J(true)),
        new SettingDefinition("PriceChangeConfirmThresholdPercent", SettingScope.Organization, SettingType.WholeNumber, J(20), Min: 1, Max: 1000),
        new SettingDefinition("InternalBarcodePrefix", SettingScope.Organization, SettingType.WholeNumber, J(20), Min: 20, Max: 29),

        // SPEC-02 / SPEC-04: branch operation
        new SettingDefinition(NearExpiry, SettingScope.OrgWithBranchOverride, SettingType.WholeNumber, J(90), Min: 1, Max: 730),
        new SettingDefinition(DoNotSell, SettingScope.OrgWithBranchOverride, SettingType.WholeNumber, J(0), Min: 0, Max: 365),
        new SettingDefinition("AdjustmentApprovalThresholdAmount", SettingScope.OrgWithBranchOverride, SettingType.Money, J("1000.00"), Min: 0, Max: 10_000_000),
        new SettingDefinition("TransfersOutEnabled", SettingScope.Branch, SettingType.Boolean, J(true)),
        new SettingDefinition("TransfersInEnabled", SettingScope.Branch, SettingType.Boolean, J(true)),
    }.ToDictionary(d => d.Key, StringComparer.Ordinal);

    // Keys with a rule that involves something outside their own value.
    internal const string NearExpiry = "NearExpiryThresholdDays";
    internal const string DoNotSell = "DoNotSellWindowDays";
    internal const string AfterHoursStart = "AuditAfterHoursStart";
    internal const string AfterHoursEnd = "AuditAfterHoursEnd";

    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
}
