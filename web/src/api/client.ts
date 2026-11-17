/**
 * Typed fetch wrapper for the Pharmacy API (API-DESIGN §5, §15).
 * - Base URL `/api/v1` (override with VITE_API_BASE_URL).
 * - Sends JSON and the UI language (Accept-Language) so server messages come back localized.
 * - Turns RFC 9457 problem details into ApiError with the stable error `code` and field errors.
 * The generated OpenAPI types (openapi-typescript) plug in here once the API exposes endpoints.
 */
export const API_BASE_URL: string = import.meta.env.VITE_API_BASE_URL ?? '/api/v1';

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly traceId?: string;
  readonly fieldErrors: Record<string, string[]>;

  constructor(status: number, code: string, message: string, traceId?: string, fieldErrors: Record<string, string[]> = {}) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.traceId = traceId;
    this.fieldErrors = fieldErrors;
  }
}

export interface ApiRequestInit extends Omit<RequestInit, 'body'> {
  body?: unknown;
  language?: 'ar' | 'en';
}

interface ProblemDetails {
  title?: string;
  status?: number;
  code?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
}

export async function apiFetch<T = unknown>(path: string, init: ApiRequestInit = {}): Promise<T> {
  const { body, language, headers: extraHeaders, ...rest } = init;
  const headers = new Headers(extraHeaders);
  headers.set('Accept', 'application/json, application/problem+json');
  if (body !== undefined) headers.set('Content-Type', 'application/json');
  if (language) headers.set('Accept-Language', language);

  let response: Response;
  try {
    response = await fetch(`${API_BASE_URL}${path}`, {
      ...rest,
      headers,
      credentials: 'include', // refresh-token cookie (ADR-005)
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(0, 'COMMON.NETWORK_ERROR', 'The server could not be reached.');
  }

  if (response.status === 204) return undefined as T;

  const text = await response.text();
  const json = parseJson(text);

  if (!response.ok) {
    const problem = (json ?? {}) as ProblemDetails;
    if (json === undefined || problem.code === undefined) {
      throw new ApiError(response.status, 'COMMON.UNEXPECTED_RESPONSE', text || response.statusText);
    }
    throw new ApiError(response.status, problem.code, problem.title ?? response.statusText, problem.traceId, problem.errors ?? {});
  }

  return json as T;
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
