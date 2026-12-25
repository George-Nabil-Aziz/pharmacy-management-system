import i18n, { type BackendModule } from 'i18next';
import { initReactI18next } from 'react-i18next';

// One JSON file per language and namespace: locales/<language>/<namespace>.json. A file is downloaded when the first page
// or component that names it in useTranslation is shown (FR-10-044).
const files = import.meta.glob<Record<string, unknown>>('./locales/*/*.json', { import: 'default' });

const backend: BackendModule = {
  type: 'backend',
  init: () => undefined,
  read: async (language, namespace) => files[`./locales/${language}/${namespace}.json`](),
};

export const NAMESPACES = [...new Set(Object.keys(files).map((path) => path.split('/').at(-1)!.replace('.json', '')))];

void i18n
  .use(backend)
  .use(initReactI18next)
  .init({
    lng: 'ar',
    supportedLngs: ['ar', 'en'],
    fallbackLng: 'en',
    // Needed on every page; the others are loaded by useTranslation.
    ns: ['common', 'errors'],
    defaultNS: 'common',
    // Error codes contain dots ("IDENTITY.INVALID_CREDENTIALS"), so the errors file is flat and read with keySeparator: false.
    interpolation: { escapeValue: false },
  });

/** Texts of a printed page. Its language can be another one than that of the interface, so useTranslation would not load it. */
export async function loadTexts(language: string, namespace: string): Promise<void> {
  await i18n.loadLanguages(language);
  await i18n.loadNamespaces(namespace);
}

export default i18n;
