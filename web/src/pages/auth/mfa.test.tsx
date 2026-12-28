import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { MfaStatus } from './mfa';
import { api, me, openAs, renderApp, stubApi } from '../../test/app';

stubApi();

const CODES = Array.from({ length: 10 }, (_, i) => `ABCD${String.fromCharCode(65 + i)}-FGHIJ`);
const status: MfaStatus = { available: true, enabled: true, enabledAt: '2026-12-28T08:00:00Z', recoveryCodesLeft: 10, requiredByPolicy: false };
const started = { secret: 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567', otpauthUri: 'otpauth://totp/Pharmacy:mona%40example.eg?secret=ABCDEFGHIJKLMNOPQRSTUVWXYZ234567&issuer=Pharmacy' };

describe('sign-in with a second step (US-01-18)', () => {
  const password = async () => {
    renderApp();
    await userEvent.click(await screen.findByRole('button', { name: 'English' }));
    await userEvent.type(await screen.findByLabelText('E-mail'), 'mona@example.eg');
    await userEvent.type(screen.getByLabelText('Password'), 'Nile-Pharma-2026{Enter}');
    await screen.findByRole('heading', { name: 'Second step' });
  };

  it('asks for the code before anything of the session exists', async () => {
    api.on('POST /auth/login', () => ({ body: { mfaRequired: true, mfaToken: 'challenge', expiresIn: 300 } }));
    api.on('POST /auth/login/mfa', () => ({ body: { accessToken: 't1' } }));
    api.on('GET /auth/me', () => ({ body: me }));
    await password();
    expect(api.sent('GET /auth/me')).toHaveLength(0);

    await userEvent.type(screen.getByLabelText('Code from the application'), '١٢٣ 456{Enter}');
    expect(await screen.findByRole('button', { name: 'Sign out' })).toBeInTheDocument();
    expect(api.sent('POST /auth/login/mfa')[0].body).toEqual({ mfaToken: 'challenge', code: '123456' });
  });

  it('takes a recovery code, empties a refused code, and starts again when the server ends the sign-in', async () => {
    api.on('POST /auth/login', () => ({ body: { mfaRequired: true, mfaToken: 'challenge', expiresIn: 300 } }));
    api.on('POST /auth/login/mfa', () => ({ status: 400, body: { code: 'IDENTITY.MFA_CODE_INVALID' } }));
    await password();
    await userEvent.click(screen.getByRole('button', { name: 'I do not have the telephone' }));
    await userEvent.type(screen.getByLabelText('Recovery code'), 'abc{Enter}');
    expect(await screen.findByText(/Enter the six digits/)).toBeInTheDocument();
    await userEvent.clear(screen.getByLabelText('Recovery code'));
    await userEvent.type(screen.getByLabelText('Recovery code'), 'abcde fghij{Enter}');
    expect(await screen.findByText(/The code is wrong or was already used/)).toBeInTheDocument();
    expect(api.sent('POST /auth/login/mfa')[0].body).toEqual({ mfaToken: 'challenge', code: 'abcdefghij' });
    expect(screen.getByLabelText('Recovery code')).toHaveValue('');

    api.on('POST /auth/login/mfa', () => ({ status: 401, body: { code: 'IDENTITY.MFA_CODE_INVALID' } }));
    await userEvent.type(screen.getByLabelText('Recovery code'), 'ABCDE-FGHIJ{Enter}');
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('Enter your password again');
  });
});

describe('turning two-step sign-in on (US-01-18, US-01-19)', () => {
  it('leads a user who has to do it from the password to the recovery codes, and nowhere else before', async () => {
    api.on('POST /auth/mfa/totp/enroll', () => ({ body: started }));
    api.on('POST /auth/mfa/totp/confirm', () => ({ body: { codes: CODES } }));
    openAs('/settings/users', { roles: ['OWNER'], permissions: ['identity.users.read'], restriction: 'MfaEnrollmentRequired' });
    expect(await screen.findByText(/requires two-step sign-in for owners and managers/)).toBeInTheDocument();
    expect(window.location.pathname).toBe('/two-step');

    await userEvent.type(screen.getByLabelText('Current password'), 'secret{Enter}');
    expect(await screen.findByRole('img', { name: 'QR code for the authenticator application' })).toBeInTheDocument();
    expect(screen.getByText('ABCD EFGH IJKL MNOP QRST UVWX YZ23 4567')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Code from the application'), '123456{Enter}');

    expect(within(await screen.findByRole('list', { name: 'Recovery codes' })).getAllByRole('listitem')).toHaveLength(10);
    api.on('GET /auth/me', () => ({ body: { ...me, restriction: null } }));
    await userEvent.click(screen.getByRole('button', { name: 'I have kept them' }));
    await waitFor(() => expect(window.location.pathname).toBe('/'));
    expect(api.sent('POST /auth/mfa/totp/enroll')[0].body).toEqual({ currentPassword: 'secret' });
  });
});

describe('two-step sign-in on the page of the account (US-01-19)', () => {
  const open = (values: Partial<MfaStatus>) => {
    api.on('GET /auth/sessions', () => ({ body: [] }));
    api.on('GET /auth/mfa', () => ({ body: { ...status, ...values } }));
    openAs('/settings/account');
  };

  it('makes new recovery codes with password and code', async () => {
    open({ recoveryCodesLeft: 2 });
    api.on('POST /auth/mfa/recovery-codes', () => ({ body: { codes: CODES } }));
    expect(await screen.findByText(/Few recovery codes are left/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'New recovery codes' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Current password'), 'secret');
    await userEvent.type(dialog.getByLabelText('Code from the application, or a recovery code'), '123456');
    await userEvent.click(dialog.getByRole('button', { name: 'New recovery codes' }));
    expect(await screen.findByText(CODES[0])).toBeInTheDocument();
    expect(api.sent('POST /auth/mfa/recovery-codes')[0].body).toEqual({ currentPassword: 'secret', code: '123456' });
  });

  it('turns it off, unless the pharmacy requires it', async () => {
    open({});
    api.on('DELETE /auth/mfa/totp', () => ({ status: 204 }));
    await userEvent.click(await screen.findByRole('button', { name: 'Turn off' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Current password'), 'secret');
    await userEvent.type(dialog.getByLabelText('Code from the application, or a recovery code'), 'ABCDE-FGHIJ');
    api.on('GET /auth/mfa', () => ({ body: { ...status, enabled: false, enabledAt: null } }));
    await userEvent.click(dialog.getByRole('button', { name: 'Turn off' }));
    expect(await screen.findByRole('link', { name: 'Turn on' })).toHaveAttribute('href', '/two-step');
  });

  it('offers no way to turn it off under the rule, and none to turn it on without a key on the server', async () => {
    open({ requiredByPolicy: true });
    expect(await screen.findByText('Required for your role; it cannot be turned off.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Turn off' })).not.toBeInTheDocument();
  });

  it('says so when the server is not set up for it', async () => {
    open({ available: false, enabled: false, enabledAt: null });
    expect(await screen.findByText(/is not set up on this server yet/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Turn on' })).not.toBeInTheDocument();
  });
});
