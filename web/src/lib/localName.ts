import type { Language } from '../stores/preferences';

/** The name in the language of the interface, or the other one when it is missing. */
export function localName(item: { nameAr?: string | null; nameEn?: string | null }, language: Language): string {
  return (language === 'ar' ? item.nameAr || item.nameEn : item.nameEn || item.nameAr) ?? '';
}
