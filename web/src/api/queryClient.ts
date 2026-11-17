import { QueryClient } from '@tanstack/react-query';
import { ApiError } from './client';

const MAX_QUERY_RETRIES = 3;

/**
 * Queries retry only network failures and server errors (5xx, including 503 COMMON.LOCK_TIMEOUT), at most 3 times.
 * Client errors (4xx) are answers, not glitches. Mutations never retry automatically: a retried sale or posting
 * must reuse its Idempotency-Key, which the calling code controls.
 */
export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        retry: (failureCount: number, error: unknown) => {
          if (failureCount >= MAX_QUERY_RETRIES) return false;
          if (error instanceof ApiError) return error.status === 0 || error.status >= 500;
          return true;
        },
        staleTime: 30_000,
        refetchOnWindowFocus: false,
      },
      mutations: { retry: false },
    },
  });
}
