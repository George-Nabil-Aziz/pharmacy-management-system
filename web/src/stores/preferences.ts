import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export type Language = 'ar' | 'en';
export type Theme = 'light' | 'dark' | 'system';

interface Preferences {
  language: Language;
  theme: Theme;
  setLanguage: (language: Language) => void;
  setTheme: (theme: Theme) => void;
}

/** Kept in the browser so the right language and theme show before sign-in (index.html reads the same key). */
export const usePreferences = create<Preferences>()(
  persist(
    (set) => ({
      language: 'ar',
      theme: 'system',
      setLanguage: (language) => set({ language }),
      setTheme: (theme) => set({ theme }),
    }),
    { name: 'pms-preferences' },
  ),
);
