namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>Effective settings for other modules: branch value, then organization value, then the default.</summary>
public interface ISettingsReader
{
    /// <summary>
    /// Reads on its own connection, so call it before opening a transaction. Always pass the branch when there is one;
    /// without it a setting that exists only per branch gives its default.
    /// </summary>
    Task<T> GetAsync<T>(Setting<T> setting, Guid organizationId, Guid? branchId, CancellationToken cancellationToken);
}

/// <summary>A setting key with the type of its value. Defaults and limits are in the settings registry (SettingsRegistry).</summary>
public sealed record Setting<T>(string Key);

/// <summary>Every setting another module can read.</summary>
public static class PharmacySettings
{
    // Formats and languages (SPEC-10)
    public static readonly Setting<string> Currency = new("Currency");
    public static readonly Setting<string> DefaultLanguage = new("DefaultLanguage");
    public static readonly Setting<string> DigitStyle = new("DigitStyle");
    public static readonly Setting<string> DateFormat = new("DateFormat");
    public static readonly Setting<string> TimeFormat = new("TimeFormat");
    public static readonly Setting<string> MedicineNameDisplay = new("MedicineNameDisplay");

    // Sign-in (SPEC-01)
    public static readonly Setting<bool> RequireMfaForOwnerAndManager = new("RequireMfaForOwnerAndManager");

    // Notifications by e-mail and in a digest (SPEC-10)
    public static readonly Setting<bool> EmailNotificationsEnabled = new("EmailNotificationsEnabled");
    public static readonly Setting<string> DigestLocalTime = new("DigestLocalTime");

    // Suspicious activity (SPEC-10); times are written HH:mm
    public static readonly Setting<int> SuspiciousVoidsPerCashierPerDay = new("SuspiciousVoidsPerCashierPerDay");
    public static readonly Setting<int> SuspiciousDiscountOverridesPerDay = new("SuspiciousDiscountOverridesPerDay");
    public static readonly Setting<string> AuditAfterHoursStart = new("AuditAfterHoursStart");
    public static readonly Setting<string> AuditAfterHoursEnd = new("AuditAfterHoursEnd");

    // Reports (SPEC-09)
    public static readonly Setting<string> ReportWeekStartDay = new("ReportWeekStartDay");
    public static readonly Setting<int> ExpenseBackdateDays = new("ExpenseBackdateDays");
    public static readonly Setting<decimal?> ExpenseApprovalThreshold = new("ExpenseApprovalThreshold");

    // Sales, returns and cash (SPEC-06)
    public static readonly Setting<bool> PricesIncludeTax = new("PricesIncludeTax");
    public static readonly Setting<IReadOnlyDictionary<string, decimal>> RoleDiscountLimits = new("RoleDiscountLimits");
    public static readonly Setting<int> ManagerOverrideTtlSeconds = new("ManagerOverrideTtlSeconds");
    public static readonly Setting<int> ReturnWindowDays = new("ReturnWindowDays");
    public static readonly Setting<bool> AllowDirectRestockOnReturn = new("AllowDirectRestockOnReturn");
    public static readonly Setting<decimal> ReturnApprovalThresholdAmount = new("ReturnApprovalThresholdAmount");
    public static readonly Setting<decimal> CashVarianceTolerance = new("CashVarianceTolerance");
    public static readonly Setting<decimal> CashVarianceNotificationThreshold = new("CashVarianceNotificationThreshold");
    public static readonly Setting<bool> AutoPrintReceipt = new("AutoPrintReceipt");
    public static readonly Setting<string> DefaultReceiptFormat = new("DefaultReceiptFormat");
    public static readonly Setting<string> ReceiptLanguage = new("ReceiptLanguage");
    public static readonly Setting<string> ReceiptFooterAr = new("ReceiptFooterAr");
    public static readonly Setting<string> ReceiptFooterEn = new("ReceiptFooterEn");

    // Catalog prices (SPEC-03)
    public static readonly Setting<bool> AllowBranchPriceOverride = new("AllowBranchPriceOverride");
    public static readonly Setting<int> PriceChangeConfirmThresholdPercent = new("PriceChangeConfirmThresholdPercent");

    // Barcodes of the pharmacy itself (SPEC-03)
    public static readonly Setting<int> InternalBarcodePrefix = new("InternalBarcodePrefix");

    // Purchasing (SPEC-05)
    public static readonly Setting<bool> AllowReceiptWithoutPurchaseOrder = new("AllowReceiptWithoutPurchaseOrder");
    public static readonly Setting<int> MinRemainingShelfLifeDaysOnReceipt = new("MinRemainingShelfLifeDaysOnReceipt");
    public static readonly Setting<decimal> PurchaseOrderApprovalThreshold = new("PurchaseOrderApprovalThreshold");
    public static readonly Setting<string> SupplierCreditLimitMode = new("SupplierCreditLimitMode");
    public static readonly Setting<decimal> OverReceiptTolerancePercent = new("OverReceiptTolerancePercent");
    public static readonly Setting<decimal> InvoicePriceTolerancePercent = new("InvoicePriceTolerancePercent");
    public static readonly Setting<decimal> InvoiceTotalToleranceAmount = new("InvoiceTotalToleranceAmount");

    // Prescriptions (SPEC-08)
    public static readonly Setting<bool> EnforcePrescriptionForRxOnly = new("EnforcePrescriptionForRxOnly");
    public static readonly Setting<int> PrescriptionValidityDays = new("PrescriptionValidityDays");
    public static readonly Setting<int> PrescriptionAttachmentMaxSizeMb = new("PrescriptionAttachmentMaxSizeMb");
    public static readonly Setting<int> PrescriptionAttachmentMaxCount = new("PrescriptionAttachmentMaxCount");
    public static readonly Setting<bool> RequireAttachmentForVerification = new("RequireAttachmentForVerification");
    public static readonly Setting<bool> AllowGenericSubstitution = new("AllowGenericSubstitution");
    public static readonly Setting<bool> RequireConsentForSubstitution = new("RequireConsentForSubstitution");
    public static readonly Setting<bool> AllowPrescriptionRefills = new("AllowPrescriptionRefills");

    // Patients (SPEC-07)
    public static readonly Setting<bool> RequireConsentForMedicalData = new("RequireConsentForMedicalData");
    public static readonly Setting<string> AllergyAlertMode = new("AllergyAlertMode");
    public static readonly Setting<bool> CollectNationalId = new("CollectNationalId");

    // Inventory and branch operation (SPEC-02, SPEC-04, SPEC-10)
    public static readonly Setting<int> NearExpiryThresholdDays = new("NearExpiryThresholdDays");
    public static readonly Setting<int> DoNotSellWindowDays = new("DoNotSellWindowDays");
    public static readonly Setting<decimal> AdjustmentApprovalThresholdAmount = new("AdjustmentApprovalThresholdAmount");
    public static readonly Setting<bool> TransfersOutEnabled = new("TransfersOutEnabled");
    public static readonly Setting<bool> TransfersInEnabled = new("TransfersInEnabled");
    public static readonly Setting<bool> LowStockNotificationsEnabled = new("LowStockNotificationsEnabled");
    public static readonly Setting<bool> ExpiryNotificationsEnabled = new("ExpiryNotificationsEnabled");
}
