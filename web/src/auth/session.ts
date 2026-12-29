import { create } from 'zustand';
import { API_BASE_URL, FROM_APP } from '../api/config';

export interface Branch {
  id: string;
  code: string;
  name: string;
  timeZone: string;
  isDefault: boolean;
}

export interface Me {
  userId: string;
  fullName: string;
  email: string;
  roles: string[];
  permissions: string[];
  /** May work in every branch, also in ones added later. */
  allBranches: boolean;
  branches: Branch[];
  mustChangePassword: boolean;
  /** What the user has to do before anything else (BR-01-023). */
  restriction?: 'PasswordChangeRequired' | 'MfaEnrollmentRequired' | null;
}

interface Session {
  /** `unknown` until the first refresh attempt after a page load has finished; `unavailable` when the server could not answer it. */
  status: 'unknown' | 'unavailable' | 'signedOut' | 'signedIn';
  /** Memory only: never stored in the browser (ADR-005). */
  accessToken: string | null;
  me: Me | null;
  /** Who was signed in last, since the page was loaded. */
  lastUserId: string | null;
}

export const useSession = create<Session>(() => ({ status: 'unknown', accessToken: null, me: null, lastUserId: null }));

const channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('pms-session');
channel?.addEventListener('message', (event) => {
  if (event.data === 'signed-out') clearSession(false);
});

/** Forgets the session in this tab and, unless it came from there, in the other tabs. */
export function clearSession(tellOtherTabs = true): void {
  useSession.setState(({ me, lastUserId }) => ({ status: 'signedOut', accessToken: null, me: null, lastUserId: me?.userId ?? lastUserId }));
  if (tellOtherTabs) channel?.postMessage('signed-out');
}

let inFlight: Promise<string | null> | null = null;

/**
 * Gets a new access token with the refresh cookie; null when the session has ended.
 * The server treats a reused refresh token as theft and ends the session, so refreshes must never overlap: one at a
 * time in this tab (shared promise) and across tabs (Web Lock).
 */
export function refreshAccessToken(): Promise<string | null> {
  inFlight ??= exclusive(requestRefresh).finally(() => {
    inFlight = null;
  });
  return inFlight;
}

function exclusive<T>(action: () => Promise<T>): Promise<T> {
  return navigator.locks ? (navigator.locks.request('pms-refresh', action) as Promise<T>) : action();
}

async function requestRefresh(): Promise<string | null> {
  const response = await fetch(`${API_BASE_URL}/auth/refresh`, { method: 'POST', credentials: 'include', headers: FROM_APP });
  if (response.status === 401) return null;
  if (!response.ok) throw new Error(`Refresh failed with ${response.status}`);
  const { accessToken } = (await response.json()) as { accessToken: string };
  useSession.setState({ accessToken });
  return accessToken;
}

/** The branch the user works in; undefined when they are not assigned to an active one. */
export function useActiveBranch(): Branch | undefined {
  return useSession((s) => s.me?.branches.find((b) => b.isDefault) ?? s.me?.branches[0]);
}

/** True for those who may also see all their branches together. */
export function useSeveralBranches(): boolean {
  return useSession((s) => (s.me?.branches.length ?? 0) > 1 && s.me!.permissions.includes('reports.organization.read'));
}

/** One permission, or several of which one is enough. */
export type Permission = string | readonly string[];

export const holds = (held: readonly string[], wanted: Permission) => [wanted].flat().some((p) => held.includes(p));

/** UI gating only; the server checks every request. */
export function useCan(permission: Permission): boolean {
  return useSession((s) => holds(s.me?.permissions ?? [], permission));
}
