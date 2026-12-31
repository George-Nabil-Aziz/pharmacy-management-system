import type { Setting } from '../../lib/useFormatSettings';
import { formatMoney, formatNumber, toWesternDigits, type FormatSettings } from '../../lib/format';

/** One entry of the settings registry of the server (GET /settings/definitions). */
export interface Definition {
  key: string;
  type: 'Boolean' | 'WholeNumber' | 'Money' | 'Text' | 'Enum' | 'PercentPerRole' | 'Percent' | 'Time';
  min: number | null;
  max: number | null;
  maxLength: number | null;
  values: string[] | null;
  /** It may be left empty: then it limits nothing. */
  optional?: boolean;
  /** The minutes of a time are a multiple of this. */
  minuteStep?: number | null;
}

/** What the inputs hold until it is saved: text, or one text for each role. */
export type Draft = string | Record<string, string>;

/** Order of the settings page. A key that is missing here is shown at the end, under "other". */
export const AREAS: Record<string, string[]> = {
  formats: ['DefaultLanguage', 'DigitStyle', 'DateFormat', 'TimeFormat', 'MedicineNameDisplay', 'Currency', 'ReportWeekStartDay'],
  sales: [
    'PricesIncludeTax', 'RoleDiscountLimits', 'ManagerOverrideTtlSeconds', 'ReturnWindowDays', 'ReturnApprovalThresholdAmount', 'AllowDirectRestockOnReturn',
    'CashVarianceTolerance', 'AllowBranchPriceOverride', 'PriceChangeConfirmThresholdPercent', 'InternalBarcodePrefix',
  ],
  expenses: ['ExpenseBackdateDays', 'ExpenseApprovalThreshold'],
  security: ['RequireMfaForOwnerAndManager', 'AuditAfterHoursStart', 'AuditAfterHoursEnd', 'SuspiciousVoidsPerCashierPerDay', 'SuspiciousDiscountOverridesPerDay'],
  receipts: ['AutoPrintReceipt', 'DefaultReceiptFormat', 'ReceiptLanguage', 'ReceiptFooterAr', 'ReceiptFooterEn'],
  stock: ['NearExpiryThresholdDays', 'DoNotSellWindowDays', 'MinRemainingShelfLifeDaysOnReceipt', 'AdjustmentApprovalThresholdAmount', 'TransfersOutEnabled', 'TransfersInEnabled'],
  purchasing: ['PurchaseOrderApprovalThreshold', 'AllowReceiptWithoutPurchaseOrder', 'OverReceiptTolerancePercent', 'SupplierCreditLimitMode', 'InvoicePriceTolerancePercent', 'InvoiceTotalToleranceAmount'],
  prescriptions: ['EnforcePrescriptionForRxOnly', 'PrescriptionValidityDays', 'RequireAttachmentForVerification', 'PrescriptionAttachmentMaxSizeMb', 'PrescriptionAttachmentMaxCount', 'AllowGenericSubstitution', 'RequireConsentForSubstitution', 'AllowPrescriptionRefills'],
  patients: ['RequireConsentForMedicalData', 'AllergyAlertMode', 'CollectNationalId'],
  notifications: ['EmailNotificationsEnabled', 'DigestLocalTime', 'LowStockNotificationsEnabled', 'ExpiryNotificationsEnabled', 'CashVarianceNotificationThreshold'],
};

export function byArea(items: Setting[]): { area: string; items: Setting[] }[] {
  const known = Object.values(AREAS).flat();
  const areas = Object.entries(AREAS).map(([area, keys]) => ({ area, items: keys.flatMap((k) => items.filter((i) => i.key === k)) }));
  return [...areas, { area: 'other', items: items.filter((i) => !known.includes(i.key)) }].filter((a) => a.items.length > 0);
}

export function toDraft(value: unknown): Draft {
  if (value === null || value === undefined) return '';
  return typeof value === 'object' ? Object.fromEntries(Object.entries(value).map(([k, v]) => [k, String(v)])) : String(value);
}

const number = (text: string, pattern: RegExp) => {
  const digits = toWesternDigits(text).trim();
  return pattern.test(digits) ? digits : undefined;
};

/** The value to send, or undefined when the text is not valid for the setting (the server checks again). */
export function parseDraft(d: Definition, draft: Draft): unknown {
  const inRange = (text: string | undefined) => (text !== undefined && Number(text) >= (d.min ?? -Infinity) && Number(text) <= (d.max ?? Infinity) ? text : undefined);
  if (typeof draft === 'object') {
    const percents = Object.entries(draft).map(([role, text]) => [role, inRange(number(text, /^\d+(\.\d+)?$/))] as const);
    return percents.some(([, p]) => p === undefined) ? undefined : Object.fromEntries(percents.map(([role, p]) => [role, Number(p)]));
  }
  if (d.optional && draft.trim() === '') return null;
  switch (d.type) {
    case 'Boolean':
      return draft === 'true';
    case 'WholeNumber': {
      const text = inRange(number(draft, /^\d{1,9}$/));
      return text === undefined ? undefined : Number(text);
    }
    case 'Time':
      return /^\d\d:\d\d$/.test(draft) ? draft : undefined;
    case 'Money':
    case 'Percent':
      return inRange(number(draft, /^\d{1,17}(\.\d{1,2})?$/));
    default:
      return draft;
  }
}

/** A value in words, for "default" and "organization value". */
export function valueText(d: Definition, value: unknown, format: FormatSettings, t: (key: string) => string): string {
  if (value === null || value === '') return t('notSet');
  switch (d.type) {
    case 'Boolean':
      return t(value ? 'common:yes' : 'common:no');
    case 'Enum':
      return t(`options.${d.key}.${String(value)}`);
    case 'WholeNumber':
      return formatNumber(Number(value), format);
    case 'Money':
      return formatMoney(Number(value), format);
    case 'Percent':
      return `${formatNumber(Number(value), format)}%`;
    case 'PercentPerRole':
      return Object.entries(value as Record<string, number>)
        .map(([role, percent]) => `${t(`roles.${role}`)} ${formatNumber(percent, format)}%`)
        .join(format.language === 'ar' ? '، ' : ', ');
    default:
      return String(value);
  }
}
