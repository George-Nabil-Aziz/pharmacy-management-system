import { describe, expect, it } from 'vitest';
import { DEFAULT_FORMAT, formatDate, formatDateTime, formatMoney, formatNumber, medicineNames, toWesternDigits } from './format';

const arab = { ...DEFAULT_FORMAT, digitStyle: 'Arab' as const };
const english = { ...arab, language: 'en' as const };

describe('formats (US-10-22-AC1)', () => {
  it('uses Eastern Arabic digits only in Arabic and only when chosen', () => {
    expect(formatNumber(1234, DEFAULT_FORMAT)).toMatch(/1.?234/);
    expect(formatNumber(1234, arab)).toMatch(/١.?٢٣٤/);
    expect(formatNumber(1234, english)).toBe('1,234');
  });

  it('shows money with two decimals and the currency', () => {
    expect(formatMoney(12.5, english)).toMatch(/EGP\s?12\.50/);
    expect(formatMoney(12.5, DEFAULT_FORMAT)).toContain('12.50');
  });

  it('never shifts a calendar date and shows moments in the branch time zone', () => {
    expect(formatDate('2027-05-31', DEFAULT_FORMAT)).toBe('31/05/2027');
    expect(formatDate('2027-05-31', { ...DEFAULT_FORMAT, dateFormat: 'yyyy-MM-dd' })).toBe('2027-05-31');
    expect(formatDateTime('2026-12-24T22:30:00Z', { ...english, timeFormat: 'H24' })).toBe('25/12/2026 00:30');
  });

  it('accepts both digit styles as input', () => {
    expect(toWesternDigits('١٢٫٥')).toBe('12.5');
    expect(toWesternDigits('۱۲3')).toBe('123');
  });

  it('orders medicine names by the setting and falls back to the existing name', () => {
    const both = { nameEn: 'Panadol', nameAr: 'بنادول' };
    expect(medicineNames(both, 'EnglishPrimary', 'ar')).toEqual({ primary: 'Panadol', secondary: 'بنادول' });
    expect(medicineNames(both, 'UiLanguagePrimary', 'ar')).toEqual({ primary: 'بنادول', secondary: 'Panadol' });
    expect(medicineNames({ nameAr: 'بنادول' }, 'EnglishPrimary', 'en')).toEqual({ primary: 'بنادول', secondary: null });
  });
});
