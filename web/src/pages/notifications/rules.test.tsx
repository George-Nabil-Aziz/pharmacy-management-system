import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const PAGE = '/settings/notification-rules';
const owner = { permissions: ['notifications.rules.manage'], allBranches: true };
const roles = [
  { value: 'OWNER', nameEn: 'Owner', nameAr: 'المالك' },
  { value: 'MANAGER', nameEn: 'Manager', nameAr: 'المدير' },
  { value: 'r9', nameEn: 'Night shift', nameAr: 'وردية الليل' },
];
const users = [{ id: 'u7', name: 'سارة' }];
const rule = {
  type: 'LOW_STOCK', severity: 'Warning', source: 'Default', mandatory: false, personal: false, enabled: true, recipientRoles: ['MANAGER'], recipientUserIds: [] as string[], deliveryMode: 'Immediate', channels: ['InApp'],
  possibleRoles: ['OWNER', 'MANAGER', 'r9'], possibleUserIds: ['u7'], etag: null as string | null,
};
const serve = (path: string, ...items: (typeof rule)[]) => api.on(`GET ${path}`, () => ({ body: { items, roles, users } }));

// US-10-11-AC1
it('changes the recipients for the whole pharmacy', async () => {
  serve('/notification-rules', rule);
  api.on('PUT /notification-rules/LOW_STOCK', () => {
    serve('/notification-rules', { ...rule, source: 'Organization', recipientRoles: ['MANAGER', 'r9'], recipientUserIds: ['u7'], etag: '"5"' });
    return { body: {} };
  });
  openAs(PAGE, owner);
  await userEvent.click(await screen.findByRole('button', { name: 'Change: Low stock' }));
  const dialog = screen.getByRole('dialog', { name: 'Low stock' });
  expect(within(dialog).getByRole('checkbox', { name: 'Manager' })).toBeChecked();
  await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Night shift' }));
  await userEvent.click(within(dialog).getByRole('checkbox', { name: 'سارة' }));
  await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }));

  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  const [sent] = api.sent('PUT /notification-rules/LOW_STOCK');
  expect(sent.body).toEqual({ enabled: true, recipientRoles: ['MANAGER', 'r9'], recipientUserIds: ['u7'], deliveryMode: 'Immediate', channels: ['InApp'] });
  expect(sent.headers.get('If-Match')).toBeNull();
  expect(within(screen.getByRole('main')).getByRole('listitem')).toHaveTextContent(/Manager.*Night shift.*سارة/);
  expect(screen.queryByRole('button', { name: /Undo/ })).not.toBeInTheDocument(); // only a branch can go back
});

// US-10-15-AC1, FR-10-028: once a day and by e-mail; what is mandatory is always told at once
it('changes when and how a notification is delivered', async () => {
  const audit = { ...rule, type: 'AUDIT_CHAIN_INTEGRITY_FAILURE', mandatory: true, recipientRoles: ['OWNER'] };
  serve('/notification-rules', rule, audit);
  api.on('PUT /notification-rules/LOW_STOCK', () => {
    serve('/notification-rules', { ...rule, deliveryMode: 'DailyDigest', channels: ['InApp', 'Email'], etag: '"5"' }, audit);
    return { body: {} };
  });
  openAs(PAGE, owner);
  await userEvent.click(await screen.findByRole('button', { name: 'Change: The audit log failed its check' }));
  expect(within(screen.getByRole('dialog')).queryByLabelText('When to tell')).not.toBeInTheDocument();
  await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancel' }));
  await userEvent.click(screen.getByRole('button', { name: 'Change: Low stock' }));
  const dialog = within(screen.getByRole('dialog'));
  await userEvent.selectOptions(dialog.getByLabelText('When to tell'), 'Once a day, all together');
  await userEvent.click(dialog.getByRole('checkbox', { name: 'Also by e-mail' }));
  await userEvent.click(dialog.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Once a day, all together')).toBeInTheDocument();
  expect(screen.getByText('E-mail')).toBeInTheDocument();
  expect(api.sent('PUT /notification-rules/LOW_STOCK')[0].body).toMatchObject({ deliveryMode: 'DailyDigest', channels: ['InApp', 'Email'] });
});

// US-10-11-AC1, US-10-11-AC3: a manager of one branch
it('shows a manager the rules of their branch, and gives a changed one back to the pharmacy', async () => {
  const path = '/branches/b1/notification-rules';
  serve(path, { ...rule, source: 'Branch', enabled: false, recipientRoles: [], etag: '"7"' });
  api.on(`DELETE ${path}/LOW_STOCK`, () => {
    serve(path, rule);
    return { status: 204 };
  });
  openAs(PAGE, { permissions: owner.permissions }, 'ar');
  expect(await screen.findByText('متوقف')).toBeInTheDocument();
  expect(screen.queryByRole('option', { name: 'الصيدلية كلها' })).not.toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'إلغاء التعديل: مخزون منخفض' }));
  await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'إلغاء التعديل' }));
  await waitFor(() => expect(screen.queryByText('متوقف')).not.toBeInTheDocument());
  expect(within(screen.getByRole('main')).getByRole('listitem')).toHaveTextContent('المدير');
});

// US-10-11-AC2, BR-10-012
it('keeps the owner in a mandatory type, and shows what somebody else changed in the meantime', async () => {
  const mandatory = { ...rule, type: 'RECONCILIATION_DRIFT_DETECTED', mandatory: true, recipientRoles: ['OWNER', 'MANAGER'], etag: '"1"' };
  serve('/notification-rules', mandatory);
  api.on('PUT /notification-rules/RECONCILIATION_DRIFT_DETECTED', () => ({ status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
  openAs(PAGE, owner);
  await userEvent.click(await screen.findByRole('button', { name: /^Change:/ }));
  const dialog = screen.getByRole('dialog');
  expect(within(dialog).queryByRole('checkbox', { name: 'Send this notification' })).not.toBeInTheDocument();
  expect(within(dialog).queryByRole('checkbox', { name: 'Owner' })).not.toBeInTheDocument();
  await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Manager' }));
  await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
  expect(api.sent('PUT /notification-rules/RECONCILIATION_DRIFT_DETECTED')[0].body).toEqual({ deliveryMode: 'Immediate', channels: ['InApp'], enabled: true, recipientRoles: ['OWNER'], recipientUserIds: [] });

  serve('/notification-rules', { ...mandatory, recipientUserIds: ['u7'], etag: '"2"' });
  await userEvent.click(await within(dialog).findByRole('button', { name: 'Reload' }));
  await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('checkbox', { name: 'سارة' })).toBeChecked());
});
