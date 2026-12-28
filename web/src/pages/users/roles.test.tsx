import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const cashier = { id: 'r1', systemCode: 'CASHIER', nameEn: 'Cashier', nameAr: 'الكاشير' };
const custom = { id: 'r2', systemCode: null, nameEn: 'Senior cashier', nameAr: 'كاشير أول' };
const permission = (code: string, nameEn: string) => ({ code, nameEn, nameAr: nameEn, descriptionEn: `About ${nameEn}`, descriptionAr: nameEn });
const groups = [
  { module: 'sales', permissions: [permission('sales.pos.sell', 'Sell'), permission('sales.returns.approve', 'Approve returns')] },
  { module: 'settings', permissions: [permission('settings.organization.manage', 'Change settings')] },
];
const admin = { roles: ['MANAGER'], permissions: ['identity.roles.read', 'identity.roles.manage', 'sales.pos.sell', 'sales.returns.approve'] };
const detail = { ...custom, description: 'Approves returns', permissions: ['sales.pos.sell'], userCount: 2, maxDiscountPercent: 7.5 };

function serve() {
  api.on('GET /roles', () => ({ body: [cashier, custom] }));
  api.on('GET /permissions', () => ({ body: groups }));
  api.on('GET /roles/r1', () => ({ body: { ...cashier, description: null, permissions: ['sales.pos.sell'], userCount: 1, maxDiscountPercent: null }, etag: '"1"' }));
  api.on('GET /roles/r2', () => ({ body: detail, etag: '"5"' }));
}

describe('custom roles (US-01-09)', () => {
  it('offers changes only to who may manage roles, and none for a built-in role', async () => {
    serve();
    const { unmount } = openAs('/settings/roles?role=r2', { permissions: ['identity.roles.read'] });
    expect(await screen.findByText('7.5%')).toBeInTheDocument();
    for (const name of ['Copy role', 'Delete role']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Edit role' })).not.toBeInTheDocument();
    unmount();

    openAs('/settings/roles', admin);
    expect(await screen.findByRole('button', { name: 'Copy role' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete role' })).not.toBeInTheDocument();
  });

  it('creates a role, and what the user does not hold cannot be ticked', async () => {
    serve();
    api.on('POST /roles', () => ({ status: 201, body: detail, etag: '"5"' }));
    openAs('/settings/roles/new', admin);
    expect(await screen.findByRole('checkbox', { name: 'Change settings' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Choose at least one permission.')).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('Name in Arabic'), 'كاشير أول');
    await userEvent.type(screen.getByLabelText('Name in English'), 'Senior cashier');
    await userEvent.type(screen.getByLabelText('Highest discount without approval (%)'), '٧.٥');
    await userEvent.click(within(screen.getByRole('group', { name: 'Sales' })).getByRole('checkbox', { name: 'Sell' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Saved. The change applies at once.')).toBeInTheDocument();
    expect(api.sent('POST /roles')[0].body).toEqual({ nameAr: 'كاشير أول', nameEn: 'Senior cashier', description: '', permissions: ['sales.pos.sell'], maxDiscountPercent: '7.5' });
  });

  it('changes a role with its version and shows what the server refuses', async () => {
    serve();
    api.on('PUT /roles/r2', () => ({ status: 409, body: { code: 'IDENTITY.ROLE_NAME_EXISTS' } }));
    openAs('/settings/roles/r2/edit', admin);
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Approve returns' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Another role has this name.')).toBeInTheDocument();
    const sent = api.sent('PUT /roles/r2')[0];
    expect(sent.headers.get('If-Match')).toBe('"5"');
    expect(sent.body).toMatchObject({ permissions: ['sales.pos.sell', 'sales.returns.approve'], maxDiscountPercent: '7.5' });
  });

  it('copies a role and opens the copy', async () => {
    serve();
    api.on('POST /roles/r1/clone', () => ({ status: 201, body: detail, etag: '"5"' }));
    openAs('/settings/roles', admin);
    await userEvent.click(await screen.findByRole('button', { name: 'Copy role' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Name in Arabic'), 'كاشير أول');
    await userEvent.type(dialog.getByLabelText('Name in English'), 'Senior cashier');
    await userEvent.click(dialog.getByRole('button', { name: 'Copy role' }));
    await waitFor(() => expect(window.location.pathname).toBe('/settings/roles/r2/edit'));
    expect(api.sent('POST /roles/r1/clone')[0].body).toEqual({ nameAr: 'كاشير أول', nameEn: 'Senior cashier' });
  });

  it('deletes a role after a question', async () => {
    serve();
    api.on('DELETE /roles/r2', () => ({ status: 204 }));
    openAs('/settings/roles?role=r2', admin);
    await userEvent.click(await screen.findByRole('button', { name: 'Delete role' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete role' }));
    expect(await screen.findByText('The role was deleted.')).toBeInTheDocument();
    expect(api.sent('DELETE /roles/r2')[0].headers.get('If-Match')).toBe('"5"');
  });
});
