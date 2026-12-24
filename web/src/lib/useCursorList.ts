import { useInfiniteQuery, type QueryKey } from '@tanstack/react-query';
import { apiFetch, withQuery } from '../api/client';

/** A long list read piece by piece, newest first. `data` holds the rows loaded so far; show LoadMore below them. */
export function useCursorList<T>(queryKey: QueryKey, path: string, params: Record<string, string | number | undefined> = {}) {
  return useInfiniteQuery({
    queryKey: [...queryKey, params],
    queryFn: ({ pageParam }) => apiFetch<{ items: T[]; nextCursor: string | null }>(withQuery(path, { ...params, cursor: pageParam })),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: (data) => data.pages.flatMap((p) => p.items),
    staleTime: 0,
  });
}
