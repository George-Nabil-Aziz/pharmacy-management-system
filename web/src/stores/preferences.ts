import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export type Language = 'ar' | 'en';
export type Theme = 'light' | 'dark' | 'system';

interface Preferences {
  language: Language;
  theme: Theme;
}

/**
 * Kept in the browser so the right language and theme show before sign-in (index.html reads the same key). Change them
 * with chooseLanguage and chooseTheme (auth/preferences), which also save them on the server.
 */
export const usePreferences = create<Preferences>()(
  persist(
    (): Preferences => ({ language: 'ar', theme: 'system' }),
    { name: 'pms-preferences' },
  ),
);
