import { useLocation } from 'react-router';

/** What the previous page wants this one to say, given with `navigate(path, { state: { message: 'saved' } })`. */
export function useHistoryMessage(): string | null {
  return (useLocation().state as { message?: string } | null)?.message ?? null;
}
