import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { apiFetch } from './api/client';
import { chooseTheme } from './auth/preferences';
import { useSession } from './auth/session';
import { api, me, openAs, renderApp, stubApi } from './test/app';

stubApi();

describe('App', () => {
  // US-10-21-AC1, FR-10-045
  it('starts at the login page in Arabic RTL and switches to English LTR', async () => {
    renderApp();
    expect(await screen.findByRole('heading', { name: 'تسجيل الدخول' })).toBeInTheDocument();
    expect(document.documentElement).toHaveAttribute('dir', 'rtl');

    await userEvent.click(screen.getByRole('button', { name: 'English' }));

    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(document.documentElement).toHaveAttribute('dir', 'ltr');
    expect(document.documentElement).toHaveAttribute('lang', 'en');
  });

  // US-10-23-AC1, FR-10-050
  it('applies the dark class for the dark theme and removes it for light', async () => {
    renderApp();
    await screen.findByRole('heading');
    act(() => chooseTheme('dark'));
    expect(document.documentElement).toHaveClass('dark');
    act(() => chooseTheme('light'));
    expect(document.documentElement).not.toHaveClass('dark');
  });

  it('signs in and out', async () => {
    api.on('POST /auth/login', () => ({ body: { accessToken: 't1' } }));
    api.on('GET /auth/me', ({ headers }) => (headers.get('Authorization') === 'Bearer t1' ? { body: me } : { status: 401, body: {} }));
    api.on('POST /auth/logout', () => ({ status: 204 }));
    renderApp();
    await userEvent.type(await screen.findByLabelText('البريد الإلكتروني'), 'mona@example.eg');
    await userEvent.type(screen.getByLabelText('كلمة المرور'), 'Nile-Pharma-2026{Enter}');

    expect(await screen.findByRole('heading', { name: 'أهلًا، منى عادل' })).toBeInTheDocument();
    expect(JSON.stringify({ ...localStorage })).not.toContain('t1');

    await userEvent.click(screen.getByRole('button', { name: 'تسجيل الخروج' }));
    expect(await screen.findByRole('heading', { name: 'تسجيل الدخول' })).toBeInTheDocument();
    // The server refuses the two endpoints that use the cookie without this header (ADR-005 §4.4).
    for (const name of ['POST /auth/refresh', 'POST /auth/logout']) expect(api.sent(name)[0].headers.get('X-Requested-With'), name).toBe('XMLHttpRequest');
  });

  // Shared computers (US-01-04): the cookie is still there, and the next page load must not bring the user back.
  it('stays signed out when the server could not be told, and tells it later', async () => {
    const page = openAs('/');
    api.on('POST /auth/logout', () => {
      throw new TypeError('Failed to fetch');
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
    await screen.findByRole('heading', { name: 'Sign in' });
    page.unmount();
    const renewals = api.sent('POST /auth/refresh').length;

    act(() => useSession.setState({ status: 'unknown', accessToken: null, me: null }));
    api.on('POST /auth/logout', () => ({ status: 204 }));
    renderApp();
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(api.sent('POST /auth/logout')).toHaveLength(2);
    expect(api.sent('POST /auth/refresh')).toHaveLength(renewals);
  });

  it.each([
    ['u1', '/settings/account'],
    ['u2', '/'],
  ])('opens the last page again only for the user who left it (%s)', async (userId, path) => {
    openAs('/settings/account');
    api.on('POST /auth/logout', () => ({ status: 204 }));
    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }));

    api.on('POST /auth/login', () => ({ body: { accessToken: 't2' } }));
    api.on('GET /auth/me', () => ({ body: { ...me, userId } }));
    await userEvent.type(await screen.findByLabelText('E-mail'), 'mona@example.eg');
    await userEvent.type(screen.getByLabelText('Password'), 'Nile-Pharma-2026{Enter}');
    await screen.findByRole('button', { name: 'Sign out' });
    expect(window.location.pathname).toBe(path);
  });

  it('forgets the cart also when the user signs out everywhere', async () => {
    openAs('/settings/account');
    api.on('GET /auth/sessions', () => ({ body: [] }));
    api.on('POST /auth/logout-all', () => ({ status: 204 }));
    localStorage.setItem('pms-cart:u1:b1', JSON.stringify({ lines: [] }));
    await userEvent.click(await screen.findByRole('button', { name: /everywhere|all devices/i }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /everywhere|all devices/i }));
    await screen.findByRole('heading', { name: 'Sign in' });
    expect(localStorage.getItem('pms-cart:u1:b1')).toBeNull();
  });

  it('explains a locked account in the user language', async () => {
    api.on('POST /auth/login', () => ({ status: 423, body: { code: 'IDENTITY.ACCOUNT_LOCKED', title: 'x', retryAfterSeconds: 900 } }));
    renderApp();
    await userEvent.type(await screen.findByLabelText('البريد الإلكتروني'), 'mona@example.eg');
    await userEvent.type(screen.getByLabelText('كلمة المرور'), 'wrong{Enter}');
    expect(await screen.findByRole('alert')).toHaveTextContent('حاول بعد 15 دقيقة');
  });

  // A restart of the server, or 30 page loads in a minute (429), does not end the session, so the page may not say so.
  it.each([429, 503])('offers to try again when the session cannot be checked (%i)', async (status) => {
    api.on('POST /auth/refresh', () => ({ status, body: { code: 'COMMON.RATE_LIMITED' } }));
    renderApp();
    const retry = await screen.findByRole('button', { name: 'إعادة المحاولة' });
    expect(screen.queryByRole('heading', { name: 'تسجيل الدخول' })).not.toBeInTheDocument();

    api.on('POST /auth/refresh', () => ({ body: { accessToken: 't2' } }));
    api.on('GET /auth/me', () => ({ body: me }));
    await userEvent.click(retry);
    expect(await screen.findByRole('heading', { name: 'أهلًا، منى عادل' })).toBeInTheDocument();
  });

  it('continues the session after a page load, and asks for a new password when that is required', async () => {
    api.on('POST /auth/refresh', () => ({ body: { accessToken: 't2' } }));
    api.on('GET /auth/me', () => ({ body: { ...me, mustChangePassword: true } }));
    renderApp();
    expect(await screen.findByRole('heading', { name: 'تغيير كلمة المرور' })).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('كلمة المرور الحالية'), 'temp');
    await userEvent.type(screen.getByLabelText('كلمة المرور الجديدة'), 'short1');
    await userEvent.click(screen.getByRole('button', { name: 'حفظ كلمة المرور' }));
    expect(await screen.findByText('استخدم 10 أحرف على الأقل.')).toBeInTheDocument();
    expect(api.sent('POST /auth/password/change')).toHaveLength(0);
  });

  it('renews an expired token once for simultaneous requests, because a reused refresh token ends the session', async () => {
    useSession.setState({ status: 'signedIn', accessToken: 'old', me });
    api.on('POST /auth/refresh', () => ({ body: { accessToken: 'new' } }));
    api.on('GET /things', ({ headers }) => (headers.get('Authorization') === 'Bearer new' ? { body: ['ok'] } : { status: 401, body: {} }));

    const results = await Promise.all([apiFetch('/things'), apiFetch('/things'), apiFetch('/things')]);

    expect(results).toEqual([['ok'], ['ok'], ['ok']]);
    expect(api.sent('POST /auth/refresh')).toHaveLength(1);
  });

  it('returns to the login page when the session has ended', async () => {
    useSession.setState({ status: 'signedIn', accessToken: 'old', me });
    api.on('GET /things', () => ({ status: 401, body: { code: 'IDENTITY.SESSION_REVOKED' } }));
    await expect(apiFetch('/things')).rejects.toMatchObject({ code: 'IDENTITY.SESSION_REVOKED' });
    await waitFor(() => expect(useSession.getState().status).toBe('signedOut'));
  });

  it('applies the language and theme kept on the server after sign-in and saves a new choice there (US-10-20)', async () => {
    openAs('/', {}, 'en');
    api.on('GET /me/preferences', () => ({ body: { language: null, theme: 'Dark', effectiveLanguage: 'en' } }));
    api.on('PUT /me/preferences', () => ({ body: {} }));
    const theme = await screen.findByLabelText('Theme');
    expect(theme).toHaveValue('dark');

    await userEvent.selectOptions(theme, 'Light');
    await waitFor(() => expect(api.sent('PUT /me/preferences')[0]?.body).toEqual({ language: null, theme: 'Light' }));
    await userEvent.click(screen.getByRole('button', { name: 'العربية' }));
    await waitFor(() => expect(api.sent('PUT /me/preferences')[1]?.body).toEqual({ language: 'ar', theme: 'Light' }));
  });

  it('shows what the server says about the password of an invitation under the field', async () => {
    window.history.replaceState(null, '', '/accept-invitation?token=abc');
    api.on('POST /auth/invitations/accept', () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { password: ['IDENTITY.PASSWORD_BLOCKLISTED'] } } }));
    renderApp();
    await userEvent.type(await screen.findByLabelText('كلمة المرور الجديدة'), 'password123');
    await userEvent.type(screen.getByLabelText('أعد كتابة كلمة المرور الجديدة'), 'password123{Enter}');
    expect(await screen.findByText('كلمة المرور شائعة جدًا. اختر غيرها.')).toBeInTheDocument();
    expect(screen.getByLabelText('كلمة المرور الجديدة')).toBeInvalid();
  });
});
