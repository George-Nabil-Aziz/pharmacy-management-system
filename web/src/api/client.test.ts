import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch, toFieldErrors } from './client';
import { createQueryClient } from './queryClient';

function respond(status: number, body: unknown, contentType = 'application/json') {
  return vi.fn().mockResolvedValue(
    new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': contentType } }),
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('apiFetch', () => {
  it('returns the parsed JSON body on success', async () => {
    vi.stubGlobal('fetch', respond(200, { status: 'ok' }));

    await expect(apiFetch<{ status: string }>('/health')).resolves.toEqual({ status: 'ok' });
  });

  it('sends JSON, the UI language and the base URL', async () => {
    const fetchMock = respond(201, { id: '1' });
    vi.stubGlobal('fetch', fetchMock);

    await apiFetch('/medicines', { method: 'POST', body: { name: 'Paracetol' }, language: 'ar' });

    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(url).toBe('/api/v1/medicines');
    const headers = new Headers(init.headers);
    expect(headers.get('Content-Type')).toBe('application/json');
    expect(headers.get('Accept-Language')).toBe('ar');
    expect(init.body).toBe(JSON.stringify({ name: 'Paracetol' }));
  });

  it('returns undefined for 204 No Content', async () => {
    vi.stubGlobal('fetch', respond(204, undefined));

    await expect(apiFetch('/sessions/current', { method: 'DELETE' })).resolves.toBeUndefined();
  });

  it('turns RFC 9457 problem details into an ApiError with code, status and field errors', async () => {
    vi.stubGlobal(
      'fetch',
      respond(
        400,
        {
          title: 'Validation failed',
          status: 400,
          code: 'COMMON.VALIDATION_FAILED',
          traceId: 'abc',
          errors: { quantity: ['COMMON.MUST_BE_POSITIVE'] },
        },
        'application/problem+json',
      ),
    );

    const error = await apiFetch('/sales', { method: 'POST', body: {} }).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(400);
    expect(apiError.code).toBe('COMMON.VALIDATION_FAILED');
    expect(apiError.traceId).toBe('abc');
    expect(toFieldErrors(apiError)).toEqual({ quantity: 'COMMON.MUST_BE_POSITIVE' });
  });

  it('reports a network failure as ApiError with status 0', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));

    const error = (await apiFetch('/health').catch((e: unknown) => e)) as ApiError;

    expect(error.status).toBe(0);
    expect(error.code).toBe('COMMON.NETWORK_ERROR');
  });

  it('handles a non-JSON error body', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('Bad gateway', { status: 502 })));

    const error = (await apiFetch('/health').catch((e: unknown) => e)) as ApiError;

    expect(error.status).toBe(502);
    expect(error.code).toBe('COMMON.UNEXPECTED_RESPONSE');
  });
});

describe('createQueryClient', () => {
  it('retries network and server errors but never client errors', () => {
    const client = createQueryClient();
    const retry = client.getDefaultOptions().queries?.retry as (count: number, error: unknown) => boolean;

    expect(retry(0, new ApiError(0, 'COMMON.NETWORK_ERROR', 'offline'))).toBe(true);
    expect(retry(0, new ApiError(503, 'COMMON.LOCK_TIMEOUT', 'busy'))).toBe(true);
    expect(retry(0, new ApiError(404, 'COMMON.NOT_FOUND', 'missing'))).toBe(false);
    expect(retry(0, new ApiError(409, 'INVENTORY.INSUFFICIENT_STOCK', 'no stock'))).toBe(false);
    expect(retry(3, new ApiError(503, 'COMMON.LOCK_TIMEOUT', 'busy'))).toBe(false);
  });

  it('never retries mutations automatically (they may not be idempotent)', () => {
    expect(createQueryClient().getDefaultOptions().mutations?.retry).toBe(false);
  });
});
