/**
 * Typed fetch wrapper for the Pharmacy API (API-DESIGN §5, §15).
 * - Base URL `/api/v1` (override with VITE_API_BASE_URL).
 * - Sends JSON and the UI language (Accept-Language) so server messages come back localized.
 * - Adds the access token and, when it has expired, renews it once and repeats the request.
 * - Turns RFC 9457 problem details into ApiError with the stable error `code` and field errors.
 * The generated OpenAPI types (openapi-typescript) plug in here once the API exposes endpoints.
 */
import { clearSession, refreshAccessToken, useSession } from '../auth/session';
import { API_BASE_URL } from './config';

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly traceId?: string;
  readonly fieldErrors: Record<string, string[]>;
  /** The whole problem body, for extra values such as `retryAfterSeconds`. */
  readonly extensions: Record<string, unknown>;

  constructor(status: number, code: string, message: string, traceId?: string, fieldErrors: Record<string, string[]> = {}, extensions: Record<string, unknown> = {}) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.traceId = traceId;
    this.fieldErrors = fieldErrors;
    this.extensions = extensions;
  }
}

/** True for an answer with this error code. */
export const hasCode = (error: unknown, code: string): error is ApiError => error instanceof ApiError && error.code === code;

export interface ApiRequestInit extends Omit<RequestInit, 'body'> {
  body?: unknown;
  language?: 'ar' | 'en';
  /** ETag of the record being changed. */
  ifMatch?: string;
  /** Keep the same key when repeating a sale or posting, so it can never happen twice. */
  idempotencyKey?: string;
}

interface ProblemDetails {
  title?: string;
  status?: number;
  code?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
}

export async function apiFetch<T = unknown>(path: string, init: ApiRequestInit = {}): Promise<T> {
  return (await apiFetchWithEtag<T>(path, init)).data;
}

/** For records that are edited later: returns the ETag to send back as `ifMatch`. */
export async function apiFetchWithEtag<T = unknown>(path: string, init: ApiRequestInit = {}): Promise<{ data: T; etag: string | null }> {
  const { body, language, ifMatch, idempotencyKey, headers: extraHeaders, ...rest } = init;
  const headers = new Headers(extraHeaders);
  headers.set('Accept', 'application/json, application/problem+json');
  if (body !== undefined) headers.set('Content-Type', 'application/json');
  // The language of the page: the server's own text is shown for a code that this version has no text for (FR-10-049).
  headers.set('Accept-Language', language ?? document.documentElement.lang);
  if (ifMatch) headers.set('If-Match', ifMatch);
  if (idempotencyKey) headers.set('Idempotency-Key', idempotencyKey);

  const response = await withAccessToken((accessToken) => {
    if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`);
    return fetch(`${API_BASE_URL}${path}`, {
      ...rest,
      headers,
      credentials: 'include', // refresh-token cookie (ADR-005)
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  });

  const etag = response.headers.get('ETag');
  if (response.status === 204) return { data: undefined as T, etag };
  return { data: readAnswer<T>(response.status, await response.text()), etag };
}

/** Sends a request with the access token and, when the token has expired, once more with a new one. */
export async function withAccessToken<R extends { status: number }>(send: (accessToken: string | null) => Promise<R>): Promise<R> {
  try {
    const accessToken = useSession.getState().accessToken;
    let response = await send(accessToken);
    if (response.status === 401 && accessToken) {
      const renewed = await refreshAccessToken();
      if (renewed) response = await send(renewed);
      if (response.status === 401) clearSession();
    }
    return response;
  } catch {
    throw new ApiError(0, 'COMMON.NETWORK_ERROR', 'The server could not be reached.');
  }
}

/** The JSON of a successful answer; throws the ApiError of any other. */
export function readAnswer<T>(status: number, text: string): T {
  const json = parseJson(text);
  if (status >= 200 && status < 300) return json as T;
  const problem = (json ?? {}) as ProblemDetails;
  if (problem.code === undefined) throw new ApiError(status, 'COMMON.UNEXPECTED_RESPONSE', text);
  throw new ApiError(status, problem.code, problem.title ?? '', problem.traceId, problem.errors ?? {}, { ...problem });
}

/** Adds the parameters that have a value to a path. */
export function withQuery(path: string, params: Record<string, string | number | undefined>): string {
  const query = new URLSearchParams(Object.entries(params).flatMap(([k, v]) => (v === undefined || v === '' ? [] : [[k, String(v)]])));
  return query.size > 0 ? `${path}?${query}` : path;
}

/** First error code per field, ready for React Hook Form `setError`. */
export function toFieldErrors(error: ApiError): Record<string, string> {
  return Object.fromEntries(
    Object.entries(error.fieldErrors)
      .filter(([, codes]) => codes.length > 0)
      .map(([field, codes]) => [field, codes[0]]),
  );
}

function parseJson(text: string): unknown {
  if (!text) return undefined;
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return undefined;
  }
}
