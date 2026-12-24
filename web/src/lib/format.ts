/** Display formats (FR-10-046…048). Totals always come from the server; nothing is calculated here. */
export interface FormatSettings {
  language: 'ar' | 'en';
  digitStyle: 'Latn' | 'Arab';
  dateFormat: 'dd/MM/yyyy' | 'yyyy-MM-dd';
  timeFormat: 'H12' | 'H24';
  currency: string;
  timeZone: string;
}

export const DEFAULT_FORMAT: FormatSettings = {
  language: 'ar',
  digitStyle: 'Latn',
  dateFormat: 'dd/MM/yyyy',
  timeFormat: 'H12',
  currency: 'EGP',
  timeZone: 'Africa/Cairo',
};

/** Eastern Arabic digits are used only in the Arabic interface. */
function locale(s: FormatSettings): string {
  return s.language === 'ar' ? `ar-EG-u-nu-${s.digitStyle.toLowerCase()}` : 'en-EG-u-nu-latn';
}

export function formatNumber(value: number, s: FormatSettings): string {
  return new Intl.NumberFormat(locale(s), { maximumFractionDigits: 4 }).format(value);
}

/** Unit prices and costs may have 4 decimals; pass that as `decimals`. */
export function formatMoney(value: number, s: FormatSettings, decimals: 2 | 4 = 2): string {
  return new Intl.NumberFormat(locale(s), { style: 'currency', currency: s.currency, minimumFractionDigits: 2, maximumFractionDigits: decimals }).format(value);
}

/** An amount without the currency, for narrow columns such as those of a receipt. */
export function formatAmount(value: number, s: FormatSettings, decimals: 2 | 4 = 2): string {
  return new Intl.NumberFormat(locale(s), { minimumFractionDigits: 2, maximumFractionDigits: decimals }).format(value);
}

/** A moment, shown in the branch time zone. */
export function formatDateTime(value: string, s: FormatSettings): string {
  const date = new Date(value);
  const time = new Intl.DateTimeFormat(locale(s), { hour: '2-digit', minute: '2-digit', hour12: s.timeFormat === 'H12', timeZone: s.timeZone }).format(date);
  return `${datePart(date, s, s.timeZone)} ${time}`;
}

/** A calendar date such as an expiry date (`2027-05-31`): no time zone may shift it. */
export function formatDate(value: string, s: FormatSettings): string {
  return datePart(new Date(`${value.slice(0, 10)}T00:00:00Z`), s, 'UTC');
}

function datePart(date: Date, s: FormatSettings, timeZone: string): string {
  const parts = new Intl.DateTimeFormat(`${locale(s)}-ca-gregory`, { day: '2-digit', month: '2-digit', year: 'numeric', timeZone }).formatToParts(date);
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? '';
  return s.dateFormat === 'yyyy-MM-dd' ? `${get('year')}-${get('month')}-${get('day')}` : `${get('day')}/${get('month')}/${get('year')}`;
}

/** Accepts ٠-٩ and ۰-۹ and the Arabic decimal and thousands separators; returns plain digits for the server. */
export function toWesternDigits(input: string): string {
  return input
    .replace(/[٠-٩]/g, (d) => String(d.charCodeAt(0) - 0x0660))
    .replace(/[۰-۹]/g, (d) => String(d.charCodeAt(0) - 0x06f0))
    .replace(/٫/g, '.')
    .replace(/٬/g, '');
}

/** Which medicine name is shown first; when it is missing, the other one is. */
export function medicineNames(
  medicine: { nameEn?: string | null; nameAr?: string | null },
  display: 'EnglishPrimary' | 'UiLanguagePrimary',
  language: 'ar' | 'en',
): { primary: string; secondary: string | null } {
  const arabicFirst = display === 'UiLanguagePrimary' && language === 'ar';
  const [first, second] = arabicFirst ? [medicine.nameAr, medicine.nameEn] : [medicine.nameEn, medicine.nameAr];
  return first ? { primary: first, secondary: second || null } : { primary: second ?? '', secondary: null };
}

/** The calendar day it is now in a time zone, as `2026-12-24`, moved by a number of days. */
export function dayIn(timeZone: string, offset = 0): string {
  const today = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit', timeZone }).format(new Date());
  const date = new Date(`${today}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + offset);
  return date.toISOString().slice(0, 10);
}
