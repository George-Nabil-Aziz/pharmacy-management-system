import { useState } from 'react';
import { apiFetch } from '../../api/client';
import { useSession } from '../../auth/session';
import { isRefusal, isTooOld } from './pos';

/** A request that was sent and whose result is not known. It may only be sent again exactly like this. */
export interface Unconfirmed {
  key: string;
  body: unknown;
  sentAt: string;
}

function read(name: string): Unconfirmed | null {
  try {
    const saved = JSON.parse(localStorage.getItem(name) ?? 'null') as Unconfirmed | null;
    return typeof saved?.key === 'string' && saved.body ? saved : null;
  } catch {
    return null;
  }
}

function write(name: string, request: Unconfirmed): void {
  try {
    localStorage.setItem(name, JSON.stringify(request));
  } catch {
    // Nothing is stored: then it can be repeated only while the page is open.
  }
}

/**
 * Sends requests that move money, like a sale of the POS: each is written down before it is sent, so that whatever happens to
 * the answer, the page or the browser, the same request is repeated with the same key until the server says what became of it
 * (CS-11). It belongs to one user, one branch and one document (`id`), and stays after a sign-out.
 * Everything else is new and gets a new key, also when it looks the same: two equal cash movements are two.
 */
export function useUnconfirmed(kind: 'return' | 'cash-movement' | 'supplier-payment' | 'expense', branchId: string, id: string) {
  const userId = useSession((s) => s.me!.userId);
  const name = `pms-unconfirmed:${kind}:${userId}:${branchId}:${id}`;
  const [waiting, setWaiting] = useState(() => read(name));

  const forget = (request: Unconfirmed) => {
    if (read(name)?.key === request.key) localStorage.removeItem(name);
    setWaiting(null);
  };

  /**
   * Sends `body` or, while a request waits, that one again. Null when nothing was sent: another window has a request that
   * waits, which comes first, or the server has forgotten the key by now.
   */
  const send = async <T>(path: string, body?: unknown): Promise<{ answer: T } | null> => {
    const known = waiting ?? read(name);
    if (known && (!waiting || isTooOld(known))) {
      setWaiting({ ...known });
      return null;
    }
    const request = known ?? { key: crypto.randomUUID(), body, sentAt: new Date().toISOString() };
    write(name, request);
    try {
      const answer = await apiFetch<T>(path, { method: 'POST', body: request.body, idempotencyKey: request.key });
      forget(request);
      return { answer };
    } catch (error) {
      if (isRefusal(error, known !== null)) forget(request);
      else setWaiting(request);
      throw error;
    }
  };

  return { waiting, expired: waiting !== null && isTooOld(waiting), send, giveUp: () => waiting && forget(waiting) };
}
