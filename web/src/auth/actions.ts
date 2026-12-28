import { ApiError, apiFetch } from '../api/client';
import { FROM_APP } from '../api/config';
import { loadPreferences, savePreferences } from './preferences';
import { forgetCarts } from '../stores/cart';
import { clearSession, refreshAccessToken, useSession, type Me } from './session';

/**
 * Set while a sign-out has not reached the server. The refresh cookie still works then and only the server can delete it, so
 * without this mark the next page load would continue the session for whoever sits at the computer.
 */
const SIGNING_OUT = 'pms-signing-out';

function markSigningOut(on: boolean): void {
  try {
    if (on) localStorage.setItem(SIGNING_OUT, '1');
    else localStorage.removeItem(SIGNING_OUT);
  } catch {
    // the browser stores nothing
  }
}

function isSigningOut(): boolean {
  try {
    return localStorage.getItem(SIGNING_OUT) !== null;
  } catch {
    return false;
  }
}

interface SignInAnswer {
  accessToken?: string;
  mfaToken?: string;
}

/** Null when the user is signed in; the token for `signInWithCode` when the second step is missing (US-01-18). */
export async function signIn(email: string, password: string): Promise<string | null> {
  const { accessToken, mfaToken } = await apiFetch<SignInAnswer>('/auth/login', { method: 'POST', body: { email, password } });
  if (!accessToken) return mfaToken!;
  await start(accessToken);
  return null;
}

export async function signInWithCode(mfaToken: string, code: string): Promise<void> {
  const { accessToken } = await apiFetch<{ accessToken: string }>('/auth/login/mfa', { method: 'POST', body: { mfaToken, code } });
  await start(accessToken);
}

async function start(accessToken: string): Promise<void> {
  markSigningOut(false); // the cookie is a new one
  useSession.setState({ accessToken });
  await loadPreferences();
  await loadMe();
}

export async function loadMe(): Promise<void> {
  const me = await apiFetch<Me>('/auth/me');
  useSession.setState({ me, status: 'signedIn' });
  savePreferences();
}

/**
 * After a page load: continue the session if the refresh cookie is still valid. Only the server can say that it has ended;
 * when it does not answer, the user can try again instead of signing in once more.
 */
export async function restoreSession(): Promise<void> {
  if (isSigningOut()) {
    await endSession();
    clearSession(false);
    return;
  }
  try {
    if (await refreshAccessToken()) {
      await loadPreferences();
      await loadMe();
    } else clearSession(false);
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) clearSession(false);
    else useSession.setState({ status: 'unavailable' });
  }
}

export async function signOut(): Promise<void> {
  markSigningOut(true);
  await endSession();
  forgetCarts();
  clearSession();
}

/** Ends every session of the user, on all devices. */
export async function signOutEverywhere(): Promise<void> {
  await apiFetch('/auth/logout-all', { method: 'POST' });
  forgetCarts();
  clearSession();
}

/** Tells the server. When it does not answer, the next page load tries again. */
async function endSession(): Promise<void> {
  try {
    await apiFetch('/auth/logout', { method: 'POST', headers: FROM_APP });
    markSigningOut(false);
  } catch {
    // the mark stays
  }
}
