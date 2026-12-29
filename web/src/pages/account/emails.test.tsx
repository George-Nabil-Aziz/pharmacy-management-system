import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it } from 'vitest';
import { api, openAs, renderApp, stubApi } from '../../test/app';

stubApi();

const PATH = '/me/notification-preferences';
const preferences = { email: 'mona@example.eg', emailConfirmed: true, emailEnabled: true, items: [{ type: 'LOW_STOCK', emailOptOut: false }, { type: 'NEAR_EXPIRY', emailOptOut: true }] };
const user = { permissions: ['notifications.read'] };

function serve(change: object = {}) {
  api.on('GET /auth/mfa', () => ({ body: { available: false, enabled: false, enabledAt: null, recoveryCodesLeft: 0, requiredByPolicy: false } }));
  api.on('GET /auth/sessions', () => ({ body: [] }));
  api.on(`GET ${PATH}`, () => ({ body: { ...preferences, ...change }, etag: '"a"' }));
}
beforeEach(() => localStorage.clear());

// US-10-15-AC1, AC2
it('the user refuses a kind of notification by e-mail', async () => {
  openAs('/settings/account', user);
  serve();
  api.on(`PUT ${PATH}`, () => {
    serve({ items: preferences.items.map((i) => ({ ...i, emailOptOut: true })) });
    return { body: {} };
  });
  expect(await screen.findByText(/Not by e-mail: Medicines near/)).toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Choose' }));
  const dialog = within(screen.getByRole('dialog'));
  expect(dialog.getByRole('checkbox', { name: 'Low stock' })).toBeChecked();
  await userEvent.click(dialog.getByRole('checkbox', { name: 'Low stock' }));
  await userEvent.click(dialog.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText(/Not by e-mail: .*Low stock/)).toBeInTheDocument();
  const [sent] = api.sent(`PUT ${PATH}`);
  expect(sent.body).toEqual({ emailOptOuts: ['LOW_STOCK', 'NEAR_EXPIRY'] });
  expect(sent.headers.get('If-Match')).toBe('"a"');
});

// US-10-15-AC1, FR-10-034
it('an address that is not confirmed gets a link, in Arabic too', async () => {
  openAs('/settings/account', user, 'ar');
  serve({ emailConfirmed: false });
  api.on('POST /me/email-confirmation', () => ({ status: 202, body: {} }));
  await userEvent.click(await screen.findByRole('button', { name: 'أرسل لي الرابط' }));
  expect(await screen.findByText(/أُرسل الرابط/)).toBeInTheDocument();
});

it('nothing is offered while the pharmacy sends no e-mails', async () => {
  openAs('/settings/account', user);
  serve({ emailEnabled: false });
  await screen.findByRole('heading', { name: 'My account' });
  await waitFor(() => expect(api.sent(`GET ${PATH}`)).not.toHaveLength(0));
  expect(screen.queryByText('Notifications by e-mail')).not.toBeInTheDocument();
});

it('the link confirms only when the button is pressed', async () => {
  api.on('POST /auth/email/confirm', () => ({ status: 204 }));
  window.history.replaceState(null, '', '/confirm-email?token=abc');
  renderApp();
  const button = await screen.findByRole('button', { name: /Confirm|تأكيد/ });
  expect(api.sent('POST /auth/email/confirm')).toHaveLength(0);
  await userEvent.click(button);
  expect(await screen.findByText(/address is confirmed|تم تأكيد بريدك/)).toBeInTheDocument();
  expect(api.sent('POST /auth/email/confirm')[0].body).toEqual({ token: 'abc' });
});
