import { apiFetch } from '../api/client';
import { FROM_APP } from '../api/config';
import { loadPreferences, savePreferences } from './preferences';
import { forgetCarts } from '../stores/cart';
import { clearSession, refreshAccessToken, useSession, type Me } from './session';

export async function signIn(email: string, password: string): Promise<void> {
  const { accessToken } = await apiFetch<{ accessToken: string }>('/auth/login', { method: 'POST', body: { email, password } });
  useSession.setState({ accessToken });
  await loadPreferences();
  await loadMe();
}

export async function loadMe(): Promise<void> {
  const me = await apiFetch<Me>('/auth/me');
  useSession.setState({ me, status: 'signedIn' });
  savePreferences();
}

/** After a page load: continue the session if the refresh cookie is still valid. */
export async function restoreSession(): Promise<void> {
  try {
    if (await refreshAccessToken()) {
      await loadPreferences();
      await loadMe();
    } else clearSession(false);
  } catch {
    clearSession(false);
  }
}

export async function signOut(): Promise<void> {
  try {
    await apiFetch('/auth/logout', { method: 'POST', headers: FROM_APP });
  } finally {
    forgetCarts();
    clearSession();
  }
}
