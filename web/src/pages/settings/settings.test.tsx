import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const limits = { min: null, max: null, maxLength: null, values: null };
const definitions = [
  { key: 'DateFormat', type: 'Enum', ...limits, values: ['dd/MM/yyyy', 'yyyy-MM-dd'] },
  { key: 'NearExpiryThresholdDays', type: 'WholeNumber', ...limits, min: 1, max: 730 },
  { key: 'DoNotSellWindowDays', type: 'WholeNumber', ...limits, min: 0, max: 365 },
  { key: 'RoleDiscountLimits', type: 'PercentPerRole', ...limits, min: 0, max: 100 },
];
const item = (key: string, value: unknown, source = 'Default', inheritedValue = value) => ({ key, value, source, inheritedValue, overridable: key.endsWith('Days') });
const items = [item('DateFormat', 'dd/MM/yyyy'), item('NearExpiryThresholdDays', 90), item('DoNotSellWindowDays', 0), item('RoleDiscountLimits', { MANAGER: 20, CASHIER: 5 })];
const row = (label: string) => within(screen.getByLabelText(label).closest<HTMLElement>('[data-setting]')!);

describe('organization settings', () => {
  it('sends only what changed, in the type of the setting', async () => {
    api.on('GET /settings/definitions', () => ({ body: definitions }));
    api.on('GET /settings/organization', () => ({ body: { items }, etag: '"a"' }));
    api.on('PATCH /settings/organization', () => ({ body: { items: items.map((i) => (i.key === 'NearExpiryThresholdDays' ? item(i.key, 60, 'Organization', 90) : i)) }, etag: '"b"' }));
    openAs('/settings/organization/settings', { permissions: ['settings.organization.manage'] });
    const days = await screen.findByLabelText('A medicine is near its expiry from (days before)');
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();

    await userEvent.clear(days);
    await userEvent.type(days, '900');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('This value is not allowed.')).toBeInTheDocument();
    expect(api.sent('PATCH /settings/organization')).toHaveLength(0);

    await userEvent.clear(days);
    await userEvent.type(days, '٦٠');
    await userEvent.clear(screen.getByLabelText('Cashier'));
    await userEvent.type(screen.getByLabelText('Cashier'), '7.5');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(api.sent('PATCH /settings/organization')[0].body).toEqual({ values: { NearExpiryThresholdDays: 60, RoleDiscountLimits: { MANAGER: 20, CASHIER: 7.5 } } });
    expect(row('A medicine is near its expiry from (days before)').getByText('Set for the organization')).toBeInTheDocument();
    expect(row('A medicine is near its expiry from (days before)').getByText('90')).toBeInTheDocument();
  });

  it('keeps what was typed when somebody else saved first, and saves it on the new version', async () => {
    let etag = '"a"';
    api.on('GET /settings/definitions', () => ({ body: definitions }));
    api.on('GET /settings/organization', () => ({ body: { items }, etag }));
    api.on('PATCH /settings/organization', ({ headers }) => (headers.get('If-Match') === '"b"' ? { body: { items }, etag: '"c"' } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    openAs('/settings/organization/settings', { permissions: ['settings.organization.manage'] });
    await userEvent.selectOptions(await screen.findByLabelText('Date format'), '2026-12-31');
    etag = '"b"';
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
    expect(screen.getByLabelText('Date format')).toHaveValue('yyyy-MM-dd');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
  });
});

// US-09-16-AC2: an optional limit can be taken away again, any other setting cannot be empty
it('an empty text removes an optional limit only', async () => {
  const limit = { key: 'ExpenseApprovalThreshold', type: 'Money', ...limits, min: 0, optional: true };
  api.on('GET /settings/definitions', () => ({ body: [...definitions, limit] }));
  api.on('GET /settings/organization', () => ({ body: { items: [...items, item(limit.key, '500.00', 'Organization', null)] }, etag: '"a"' }));
  api.on('PATCH /settings/organization', () => ({ body: { items: [...items, item(limit.key, null, 'Organization', null)] }, etag: '"b"' }));
  openAs('/settings/organization/settings', { permissions: ['settings.organization.manage'] });
  const [amount, days] = [await screen.findByLabelText('An expense needs approval from'), screen.getByLabelText('A medicine is near its expiry from (days before)')];
  expect(row('An expense needs approval from').getByText('Not set')).toBeInTheDocument();
  await userEvent.clear(days);
  await userEvent.clear(amount);
  await userEvent.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('This value is not allowed.')).toBeInTheDocument();
  await userEvent.type(days, '90');
  await userEvent.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Saved.')).toBeInTheDocument();
  expect(api.sent('PATCH /settings/organization')[0].body).toEqual({ values: { ExpenseApprovalThreshold: null } });
});

describe('unsaved settings', () => {
  const leave = () => userEvent.click(screen.getAllByRole('link', { name: 'Home' })[0]);

  it('asks before changes are lost, but not after they are saved or discarded', async () => {
    api.on('GET /settings/definitions', () => ({ body: definitions }));
    api.on('GET /settings/organization', () => ({ body: { items }, etag: '"a"' }));
    api.on('PATCH /settings/organization', () => ({ body: { items }, etag: '"b"' }));
    openAs('/settings/organization/settings', { permissions: ['settings.organization.manage'] });
    await userEvent.selectOptions(await screen.findByLabelText('Date format'), '2026-12-31');
    await leave();
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Stay on this page' }));
    expect(screen.getByLabelText('Date format')).toHaveValue('yyyy-MM-dd');

    await userEvent.click(screen.getByRole('button', { name: 'Discard changes' }));
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
    await userEvent.selectOptions(screen.getByLabelText('Date format'), '2026-12-31');
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText('Saved.');
    await leave();
    await waitFor(() => expect(window.location.pathname).toBe('/'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('settings that somebody else changes', () => {
  // The bell, the formats and other parts of every page read the settings too, so a newer version can arrive while somebody types.
  it('refuses to save over a change that arrived meanwhile', async () => {
    let etag = '"a"';
    api.on('GET /settings/definitions', () => ({ body: definitions }));
    api.on('GET /settings/organization', () => ({ body: { items }, etag }));
    api.on('PATCH /settings/organization', ({ headers }) => (headers.get('If-Match') === '"b"' ? { body: { items }, etag: '"c"' } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    const { queries } = openAs('/settings/organization/settings', { permissions: ['settings.organization.manage'] });
    await userEvent.selectOptions(await screen.findByLabelText('Date format'), '2026-12-31');
    etag = '"b"';
    await queries.refetchQueries({ queryKey: ['org', 'settings'] });
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
  });
});

describe('branch settings', () => {
  it('shows the source and the inherited value, and removes the value of the branch', async () => {
    let own = true;
    api.on('GET /settings/definitions', () => ({ body: definitions }));
    api.on('GET /branches/b1/settings', () => ({ body: { items: [items[0], item('NearExpiryThresholdDays', own ? 30 : 90, own ? 'Branch' : 'Organization', 90), items[2]] }, etag: '"a"' }));
    api.on('DELETE /branches/b1/settings/NearExpiryThresholdDays', () => {
      own = false;
      return { status: 204 };
    });
    api.on('PATCH /branches/b1/settings', () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { DoNotSellWindowDays: ['ORG.SETTING_CONFLICT'] } } }));
    openAs('/settings/branches/b1/settings', { permissions: ['settings.branch.manage'] }, 'ar');
    const label = 'يُعد الدواء قريب الانتهاء قبل (بالأيام)';
    expect(await screen.findByLabelText(label)).toHaveValue('30');
    expect(row(label).getByText('مضبوطة لهذا الفرع')).toBeInTheDocument();
    expect(row(label).getByText('90')).toBeInTheDocument();
    expect(screen.queryByLabelText('صيغة التاريخ')).not.toBeInTheDocument(); // only for the whole organization

    await userEvent.click(screen.getByRole('button', { name: 'إزالة ضبط الفرع' }));
    await waitFor(() => expect(screen.getByLabelText(label)).toHaveValue('90'));
    expect(row(label).getByText('مضبوطة للمنشأة')).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('إيقاف البيع قبل انتهاء الصلاحية (بالأيام)'), '9');
    await userEvent.click(screen.getByRole('button', { name: 'حفظ' }));
    expect(await screen.findByText(/مدة إيقاف البيع أطول/)).toBeInTheDocument();
  });
});
