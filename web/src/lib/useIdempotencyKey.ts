import { useRef } from 'react';

/**
 * The Idempotency-Key of one operation: the same key as long as the same data is sent, so pressing the button again after
 * a lost connection never records it twice; a new key when the data changed.
 */
export function useIdempotencyKey(): (body: unknown) => string {
  const last = useRef<{ body: string; key: string } | null>(null);
  return (body) => {
    const text = JSON.stringify(body);
    if (last.current?.body !== text) last.current = { body: text, key: crypto.randomUUID() };
    return last.current.key;
  };
}
