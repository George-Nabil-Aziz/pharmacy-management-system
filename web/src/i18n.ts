import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';

// One JSON file per language and namespace: locales/<language>/<namespace>.json
const files = import.meta.glob<Record<string, unknown>>('./locales/*/*.json', { eager: true, import: 'default' });

const resources: Record<string, Record<string, Record<string, unknown>>> = {};
for (const [path, content] of Object.entries(files)) {
  const [language, file] = path.split('/').slice(-2);
  (resources[language] ??= {})[file.replace('.json', '')] = content;
}

void i18n.use(initReactI18next).init({
  resources,
  lng: 'ar',
  fallbackLng: 'en',
  defaultNS: 'common',
  // Error codes contain dots ("IDENTITY.INVALID_CREDENTIALS"), so the errors file is flat and read with keySeparator: false.
  interpolation: { escapeValue: false },
});

export default i18n;
