import type { Language } from '../stores/preferences';

/** The name in the language of the interface, or the other one when it is missing. */
export function localName(item: { nameAr?: string | null; nameEn?: string | null }, language: Language): string {
  return (language === 'ar' ? item.nameAr || item.nameEn : item.nameEn || item.nameAr) ?? '';
}

/** The same for the names the catalog sends as `{ en, ar }`. */
export function localized(name: { en: string; ar: string | null }, language: Language): string {
  return localName({ nameEn: name.en, nameAr: name.ar }, language);
}
