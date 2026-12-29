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
  /** Uploads get their answer after this. */
  uploadsWaitFor: undefined as Promise<void> | undefined,
  /** The requests made so far to one endpoint. */
  sent: (name: string) => api.requests.filter((r) => r.name === name),
};

export const me: Me = {
  userId: 'u1', fullName: 'منى عادل', email: 'mona@example.eg', roles: ['CASHIER'], permissions: ['sales.pos.sell'], allBranches: false,
  branches: [{ id: 'b1', code: 'CAI01', name: 'الفرع الرئيسي', timeZone: 'Africa/Cairo', isDefault: true }], mustChangePassword: false,
};

function answer(method: string, path: string, headers: Headers, body: unknown): Response {
  const url = new URL(path, 'http://localhost');
  const request = { method, url, headers, body };
  const name = `${method} ${url.pathname.replace('/api/v1', '')}`;
  api.requests.push({ ...request, name });
  const reply = api.handlers[name]?.(request) ?? { status: 404, body: { code: 'COMMON.NOT_FOUND' } };
  return new Response(reply.body === undefined ? null : JSON.stringify(reply.body), { status: reply.status ?? 200, headers: reply.etag ? { ETag: reply.etag } : {} });
}

/** An upload: `api.sent(…)[0].body` is its FormData. */
class StubUpload {
  upload: { onprogress?: (e: { lengthComputable: boolean; loaded: number; total: number }) => void } = {};
  onload?: () => void;
  status = 0;
  responseText = '';
  private request = { method: '', path: '', headers: new Headers() };
  open(method: string, path: string) {
    this.request = { ...this.request, method, path };
  }
  setRequestHeader(name: string, value: string) {
    this.request.headers.set(name, value);
  }
  send(body: FormData) {
    const { method, path, headers } = this.request;
    this.upload.onprogress?.({ lengthComputable: true, loaded: 1, total: 2 });
    setTimeout(async () => {
      await api.uploadsWaitFor;
      const response = answer(method, path, headers, body);
      this.status = response.status;
      this.responseText = await response.text();
      this.onload?.();
    });
  }
}

/** Call once in a test file: replaces fetch and starts every test signed out, in Arabic. */
export function stubApi() {
  beforeEach(() => {
    api.requests = [];
    api.uploadsWaitFor = undefined;
    api.handlers = { 'POST /auth/refresh': () => ({ status: 401, body: { code: 'IDENTITY.REFRESH_TOKEN_INVALID' } }) };
    vi.stubGlobal('fetch', async (path: string, init: RequestInit = {}) => answer(init.method ?? 'GET', path, new Headers(init.headers), init.body ? (JSON.parse(init.body as string) as unknown) : undefined));
    vi.stubGlobal('XMLHttpRequest', StubUpload);
    window.history.replaceState(null, '', '/');
    useSession.setState({ status: 'unknown', accessToken: null, me: null });
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    act(() => usePreferences.setState({ language: 'ar', theme: 'system' }));
  });
}

export function renderApp() {
  const queries = createQueryClient();
  const page = render(
    <QueryClientProvider client={queries}>
      <App />
    </QueryClientProvider>,
  );
  return { ...page, queries };
}

/** Opens a page as a signed-in user with these permissions. */
export function openAs(path: string, user: Partial<Me> = {}, language: 'ar' | 'en' = 'en') {
  window.history.replaceState(null, '', path);
  api.on('POST /auth/refresh', () => ({ body: { accessToken: 't' } }));
  api.on('GET /auth/me', () => ({ body: { ...me, ...user } }));
  api.on('GET /me/notification-preferences', () => ({ body: { email: 'mona@example.eg', emailConfirmed: true, emailEnabled: false, items: [] } }));
  api.on('GET /me/preferences', () => ({ body: { language, theme: 'System', effectiveLanguage: language } }));
  return renderApp();
}
