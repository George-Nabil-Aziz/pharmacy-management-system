import { useInfiniteQuery, type QueryKey } from '@tanstack/react-query';
import { apiFetch, withQuery } from '../api/client';

/**
 * A long list read piece by piece, newest first. `data` holds the rows loaded so far; show LoadMore below them. `logged` is for medical
 * data: the server records every reading, so nothing is read again by itself, and it leaves the memory with the page.
 */
export function useCursorList<T>(queryKey: QueryKey, path: string, params: Record<string, string | number | undefined> = {}, { logged = false, headers }: { logged?: boolean; headers?: Record<string, string> } = {}) {
  return useInfiniteQuery({
    queryKey: [...queryKey, params],
    queryFn: ({ pageParam }) => apiFetch<{ items: T[]; nextCursor: string | null }>(withQuery(path, { ...params, cursor: pageParam }), { headers }),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => data.pages.flatMap((p) => p.items),
    ...(logged ? { staleTime: Infinity, gcTime: 0, refetchOnReconnect: false } : { staleTime: 0 }),
  });
}
