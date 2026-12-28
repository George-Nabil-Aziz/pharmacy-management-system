import { apiFetch } from '../api/client';
import { usePreferences, type Language, type Theme } from '../stores/preferences';
import { useSession } from './session';

interface ServerPreferences {
  /** Null: follow the organization. */
  language: Language | null;
  theme: 'Light' | 'Dark' | 'System';
  effectiveLanguage: Language;
}

let ownLanguage: Language | null = null;
let unsaved = false;
let saving: Promise<unknown> = Promise.resolve();

/** After sign-in the choice kept on the server replaces the one of this browser (US-10-20). */
export async function loadPreferences(): Promise<void> {
  try {
    const saved = await apiFetch<ServerPreferences>('/me/preferences');
    ownLanguage = saved.language;
    unsaved = false;
    usePreferences.setState({ language: saved.effectiveLanguage, theme: saved.theme.toLowerCase() as Theme });
  } catch {
    // Not worth blocking the sign-in: the choice of this browser stays.
  }
}

export function chooseLanguage(language: Language): void {
  usePreferences.setState({ language });
  if (useSession.getState().status !== 'signedIn') return;
  ownLanguage = language;
  unsaved = true;
  savePreferences();
}

export function chooseTheme(theme: Theme): void {
  usePreferences.setState({ theme });
  if (useSession.getState().status !== 'signedIn') return;
  unsaved = true;
  savePreferences();
}

/** Saves a choice of the signed-in user. The server refuses it until a temporary password is changed or two-step sign-in is on; loadMe then repeats it. */
export function savePreferences(): void {
  const { me } = useSession.getState();
  if (!unsaved || !me || me.mustChangePassword || me.restriction) return;
  unsaved = false;
  const { theme } = usePreferences.getState();
  const body = { language: ownLanguage, theme: theme[0].toUpperCase() + theme.slice(1) };
  // One at a time, so the last choice is also the last one saved. If it fails, the choice still applies in this browser.
  saving = saving.then(() => apiFetch('/me/preferences', { method: 'PUT', body })).catch(() => undefined);
}
