import { chooseLanguage } from '../auth/preferences';
import { Button } from '../ui/Button';
import { usePreferences } from '../stores/preferences';

/** Always written in the language it switches to, so a reader of that language can find it. */
export function LanguageButton() {
  const language = usePreferences((s) => s.language);
  const other = language === 'ar' ? 'en' : 'ar';
  return (
    <Button variant="quiet" lang={other} onClick={() => chooseLanguage(other)}>
      {LANGUAGE_NAMES[other]}
    </Button>
  );
}

const LANGUAGE_NAMES = { ar: 'العربية', en: 'English' };
