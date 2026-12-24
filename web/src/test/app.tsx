import { QueryClientProvider } from '@tanstack/react-query';
import { act, render } from '@testing-library/react';
import { afterEach, beforeEach, vi } from 'vitest';
import App from '../App';
import { createQueryClient } from '../api/queryClient';
import { useSession, type Me } from '../auth/session';
import { usePreferences } from '../stores/preferences';

interface StubRequest {
  method: string;
  url: URL;
  headers: Headers;
  body: unknown;
}
type Handler = (request: StubRequest) => { status?: number; body?: unknown; etag?: string };

/** The API of the current test: `api.on('GET /users', () => ({ body: … }))`. Paths are without /api/v1 and the query. */
export const api = {
  handlers: {} as Record<string, Handler>,
  requests: [] as (StubRequest & { name: string })[],
  on(name: string, handler: Handler) {
    api.handlers[name] = handler;
  },
  /** The requests made so far to one endpoint. */
  sent: (name: string) => api.requests.filter((r) => r.name === name),
};

export const me: Me = {
  userId: 'u1', fullName: 'منى عادل', email: 'mona@example.eg', roles: ['CASHIER'], permissions: ['sales.pos.sell'], allBranches: false,
  branches: [{ id: 'b1', code: 'CAI01', name: 'الفرع الرئيسي', timeZone: 'Africa/Cairo', isDefault: true }], mustChangePassword: false,
};

/** Call once in a test file: replaces fetch and starts every test signed out, in Arabic. */
export function stubApi() {
  beforeEach(() => {
    api.requests = [];
    api.handlers = { 'POST /auth/refresh': () => ({ status: 401, body: { code: 'IDENTITY.REFRESH_TOKEN_INVALID' } }) };
    vi.stubGlobal('fetch', async (path: string, init: RequestInit = {}) => {
      const url = new URL(path, 'http://localhost');
      const request = { method: init.method ?? 'GET', url, headers: new Headers(init.headers), body: init.body ? (JSON.parse(init.body as string) as unknown) : undefined };
      const name = `${request.method} ${url.pathname.replace('/api/v1', '')}`;
      api.requests.push({ ...request, name });
      const { status = 200, body, etag } = api.handlers[name]?.(request) ?? { status: 404, body: { code: 'COMMON.NOT_FOUND' } };
      return new Response(body === undefined ? null : JSON.stringify(body), { status, headers: etag ? { ETag: etag } : {} });
    });
    window.history.replaceState(null, '', '/');
    useSession.setState({ status: 'unknown', accessToken: null, me: null });
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    act(() => usePreferences.setState({ language: 'ar', theme: 'system' }));
  });
}

export function renderApp() {
  return render(
    <QueryClientProvider client={createQueryClient()}>
      <App />
    </QueryClientProvider>,
  );
}

/** Opens a page as a signed-in user with these permissions. */
export function openAs(path: string, user: Partial<Me> = {}, language: 'ar' | 'en' = 'en') {
  window.history.replaceState(null, '', path);
  api.on('POST /auth/refresh', () => ({ body: { accessToken: 't' } }));
  api.on('GET /auth/me', () => ({ body: { ...me, ...user } }));
  api.on('GET /me/preferences', () => ({ body: { language, theme: 'System', effectiveLanguage: language } }));
  return renderApp();
}
