import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import App from './App';
import { apiFetch } from './api/client';
import { useSession } from './auth/session';
import { usePreferences } from './stores/preferences';

type Handler = (request: { method: string; headers: Headers; body: unknown }) => { status?: number; body?: unknown };
let handlers: Record<string, Handler>;
let calls: string[];

const me = {
  userId: 'u1', fullName: 'منى عادل', email: 'mona@example.eg', roles: ['CASHIER'], permissions: ['sales.pos.sell'],
  branches: [{ id: 'b1', code: 'CAI01', name: 'الفرع الرئيسي', timeZone: 'Africa/Cairo', isDefault: true }], mustChangePassword: false,
};
const signedOut: Handler = () => ({ status: 401, body: { code: 'IDENTITY.REFRESH_TOKEN_INVALID' } });

beforeEach(() => {
  calls = [];
  handlers = { 'POST /auth/refresh': signedOut };
  vi.stubGlobal('fetch', async (url: string, init: RequestInit = {}) => {
    const name = `${init.method ?? 'GET'} ${url.replace('/api/v1', '')}`;
    calls.push(name);
    const { status = 200, body } = handlers[name]?.({ method: init.method ?? 'GET', headers: new Headers(init.headers), body: init.body ? JSON.parse(init.body as string) : undefined }) ?? { status: 404, body: { code: 'COMMON.NOT_FOUND' } };
    return new Response(body === undefined ? null : JSON.stringify(body), { status });
  });
  window.history.replaceState(null, '', '/');
  useSession.setState({ status: 'unknown', accessToken: null, me: null });
});

afterEach(() => {
  vi.unstubAllGlobals();
  act(() => usePreferences.setState({ language: 'ar', theme: 'system' }));
});

describe('App', () => {
  it('starts at the login page in Arabic RTL and switches to English LTR', async () => {
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'تسجيل الدخول' })).toBeInTheDocument();
    expect(document.documentElement).toHaveAttribute('dir', 'rtl');

    await userEvent.click(screen.getByRole('button', { name: 'English' }));

    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(document.documentElement).toHaveAttribute('dir', 'ltr');
    expect(document.documentElement).toHaveAttribute('lang', 'en');
  });

  it('applies the dark class for the dark theme and removes it for light', async () => {
    render(<App />);
    await screen.findByRole('heading');
    act(() => usePreferences.getState().setTheme('dark'));
    expect(document.documentElement).toHaveClass('dark');
    act(() => usePreferences.getState().setTheme('light'));
    expect(document.documentElement).not.toHaveClass('dark');
  });

  it('signs in and out', async () => {
    handlers['POST /auth/login'] = () => ({ body: { accessToken: 't1' } });
    handlers['GET /auth/me'] = ({ headers }) => (headers.get('Authorization') === 'Bearer t1' ? { body: me } : { status: 401, body: {} });
    handlers['POST /auth/logout'] = () => ({ status: 204 });
    render(<App />);
    await userEvent.type(await screen.findByLabelText('البريد الإلكتروني'), 'mona@example.eg');
    await userEvent.type(screen.getByLabelText('كلمة المرور'), 'Nile-Pharma-2026{Enter}');

    expect(await screen.findByRole('heading', { name: 'أهلًا، منى عادل' })).toBeInTheDocument();
    expect(JSON.stringify({ ...localStorage })).not.toContain('t1');

    await userEvent.click(screen.getByRole('button', { name: 'تسجيل الخروج' }));
    expect(await screen.findByRole('heading', { name: 'تسجيل الدخول' })).toBeInTheDocument();
  });

  it('explains a locked account in the user language', async () => {
    handlers['POST /auth/login'] = () => ({ status: 423, body: { code: 'IDENTITY.ACCOUNT_LOCKED', title: 'x', retryAfterSeconds: 900 } });
    render(<App />);
    await userEvent.type(await screen.findByLabelText('البريد الإلكتروني'), 'mona@example.eg');
    await userEvent.type(screen.getByLabelText('كلمة المرور'), 'wrong{Enter}');
    expect(await screen.findByRole('alert')).toHaveTextContent('حاول بعد 15 دقيقة');
  });

  it('continues the session after a page load, and asks for a new password when that is required', async () => {
    handlers['POST /auth/refresh'] = () => ({ body: { accessToken: 't2' } });
    handlers['GET /auth/me'] = () => ({ body: { ...me, mustChangePassword: true } });
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'تغيير كلمة المرور' })).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('كلمة المرور الحالية'), 'temp');
    await userEvent.type(screen.getByLabelText('كلمة المرور الجديدة'), 'short1');
    await userEvent.click(screen.getByRole('button', { name: 'حفظ كلمة المرور' }));
    expect(await screen.findByText('استخدم 10 أحرف على الأقل.')).toBeInTheDocument();
    expect(calls).not.toContain('POST /auth/password/change');
  });

  it('renews an expired token once for simultaneous requests, because a reused refresh token ends the session', async () => {
    useSession.setState({ status: 'signedIn', accessToken: 'old', me });
    handlers['POST /auth/refresh'] = () => ({ body: { accessToken: 'new' } });
    handlers['GET /things'] = ({ headers }) => (headers.get('Authorization') === 'Bearer new' ? { body: ['ok'] } : { status: 401, body: {} });

    const results = await Promise.all([apiFetch('/things'), apiFetch('/things'), apiFetch('/things')]);

    expect(results).toEqual([['ok'], ['ok'], ['ok']]);
    expect(calls.filter((c) => c === 'POST /auth/refresh')).toHaveLength(1);
  });

  it('returns to the login page when the session has ended', async () => {
    useSession.setState({ status: 'signedIn', accessToken: 'old', me });
    handlers['GET /things'] = () => ({ status: 401, body: { code: 'IDENTITY.SESSION_REVOKED' } });
    await expect(apiFetch('/things')).rejects.toMatchObject({ code: 'IDENTITY.SESSION_REVOKED' });
    await waitFor(() => expect(useSession.getState().status).toBe('signedOut'));
  });
});
