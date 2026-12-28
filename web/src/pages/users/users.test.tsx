import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { User } from './users';

stubApi();

const roles = [
  { id: 'r1', systemCode: 'OWNER', nameEn: 'Owner', nameAr: 'المالك' },
  { id: 'r2', systemCode: 'MANAGER', nameEn: 'Manager', nameAr: 'المدير' },
  { id: 'r3', systemCode: 'CASHIER', nameEn: 'Cashier', nameAr: 'الكاشير' },
];
const cashier: User = {
  id: 'u2', email: 'ali@example.eg', fullName: 'علي حسن', phoneNumber: '+201012345678', preferredLanguage: 'ar', status: 'Active', lockedUntil: null, mustChangePassword: false,
  allBranches: false, roles: [roles[2]], branches: [{ branchId: 'b1', isDefault: true }], createdAt: '2026-12-01T08:00:00Z',
};
const reader = ['identity.users.read', 'identity.roles.read'];
const manager = { roles: ['MANAGER'], permissions: [...reader, 'identity.users.create', 'identity.users.update', 'identity.users.deactivate', 'identity.users.reset-password', 'org.branch-assignments.manage', 'identity.sessions.read', 'identity.sessions.revoke'] };
const owner = { ...manager, roles: ['OWNER'], allBranches: true };

function serve(user: User = cashier) {
  api.on('GET /roles', () => ({ body: roles }));
  api.on('GET /users', () => ({ body: { items: [user], page: 1, pageSize: 25, totalCount: 60 } }));
  api.on(`GET /users/${user.id}`, () => ({ body: user, etag: '"1"' }));
  api.on(`GET /users/${user.id}/login-attempts`, () => ({ body: { items: [], nextCursor: null } }));
  api.on(`GET /users/${user.id}/sessions`, () => ({ body: [] }));
}

describe('users list', () => {
  it('filters on the server, keeps the filters in the address and starts again at page 1', async () => {
    serve();
    openAs('/settings/users', manager);
    expect(await screen.findByRole('link', { name: 'علي حسن' })).toHaveAttribute('href', '/settings/users/u2');
    expect(screen.getByText('Page 1 of 3 (60 in total)')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Next' }));
    await waitFor(() => expect(api.sent('GET /users').at(-1)?.url.search).toBe('?page=2'));
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Locked');
    await userEvent.type(screen.getByLabelText('Search by name or e-mail'), 'ali');
    await waitFor(() => expect(api.sent('GET /users').at(-1)?.url.search).toBe('?search=ali&status=Locked'));
    expect(window.location.search).toContain('status=Locked');
  });

  it('is not reachable without permission, and its actions are hidden from a reader', async () => {
    serve();
    const { unmount } = openAs('/settings/users', { permissions: [] });
    expect(await screen.findByText('You do not have permission to do this.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Users' })).not.toBeInTheDocument();
    expect(api.sent('GET /users')).toHaveLength(0);
    unmount();

    openAs('/settings/users', { permissions: reader });
    await screen.findByRole('link', { name: 'علي حسن' });
    expect(screen.queryByRole('link', { name: 'Add a user' })).not.toBeInTheDocument();
  });
});

describe('new user', () => {
  it('shows the temporary password once and offers to copy it', async () => {
    serve();
    api.on('POST /users', () => ({ status: 201, body: { id: 'u2', status: 'Active', temporaryPassword: 'Abc123Xyz789' } }));
    openAs('/settings/users/new', manager);
    await userEvent.selectOptions(await screen.findByLabelText('First sign-in'), 'Temporary password');
    await userEvent.type(screen.getByLabelText('Full name'), 'Ali Hassan');
    await userEvent.type(screen.getByLabelText('E-mail'), 'ali@example.eg');
    await userEvent.type(screen.getByLabelText('Phone number'), '٠١٠ ١٢٣٤ ٥٦٧٨');
    expect(screen.queryByLabelText('Owner')).not.toBeInTheDocument(); // only an owner makes an owner
    await userEvent.click(screen.getByLabelText('Cashier'));
    await userEvent.click(screen.getByRole('button', { name: 'Create the user' }));

    expect(await screen.findByText('Abc123Xyz789')).toBeInTheDocument();
    expect(api.sent('POST /users')[0].body).toEqual({
      email: 'ali@example.eg', fullName: 'Ali Hassan', phoneNumber: '01012345678', preferredLanguage: 'ar', roleIds: ['r3'], allBranches: false, branches: [{ branchId: 'b1', isDefault: true }],
    });
    await userEvent.setup().click(screen.getByRole('button', { name: 'Copy' })); // setup() adds a clipboard to jsdom
    expect(await navigator.clipboard.readText()).toBe('Abc123Xyz789');

    await userEvent.click(screen.getByRole('button', { name: 'Handed over, hide it' }));
    expect(await screen.findByRole('heading', { name: 'علي حسن' })).toBeInTheDocument();
    expect(screen.queryByText('Abc123Xyz789')).not.toBeInTheDocument();
  });

  it('checks the fields first, then shows what the server refuses under its field, in Arabic', async () => {
    serve();
    api.on('POST /users/invitations', () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { branches: ['IDENTITY.BRANCH_INVALID'] } } }));
    openAs('/settings/users/new', manager, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'إرسال الدعوة' }));
    expect(await screen.findByText('اختر دورًا واحدًا على الأقل.')).toBeInTheDocument();
    expect(api.sent('POST /users/invitations')).toHaveLength(0);

    await userEvent.type(screen.getByLabelText('الاسم الكامل'), 'علي حسن');
    await userEvent.type(screen.getByLabelText('البريد الإلكتروني'), 'ali@example.eg');
    await userEvent.click(screen.getByLabelText('الكاشير'));
    await userEvent.click(screen.getByRole('button', { name: 'إرسال الدعوة' }));
    const branches = screen.getByRole('group', { name: 'الفروع' });
    expect(await within(branches).findByRole('alert')).toHaveTextContent('أحد الفروع غير نشط أو مكرر.');
  });
});

describe('unsaved new user', () => {
  it('asks before typed values are lost, but not when nothing was typed', async () => {
    serve();
    openAs('/settings/users/new', manager);
    await screen.findByLabelText('Full name');
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(await screen.findByRole('link', { name: 'Add a user' }));
    await userEvent.click(await screen.findByLabelText('Cashier'));
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Stay on this page' }));
    expect(screen.getByLabelText('Cashier')).toBeChecked();
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Leave without saving' }));
    expect(await screen.findByRole('link', { name: 'Add a user' })).toBeInTheDocument();
  });

  it('opens the invited user without a question', async () => {
    serve();
    api.on('POST /users/invitations', () => ({ status: 201, body: { userId: 'u2' } }));
    openAs('/settings/users/new', manager);
    await userEvent.type(await screen.findByLabelText('Full name'), 'Ali Hassan');
    await userEvent.type(screen.getByLabelText('E-mail'), 'ali@example.eg');
    await userEvent.click(screen.getByLabelText('Cashier'));
    await userEvent.click(screen.getByRole('button', { name: 'Send the invitation' }));
    expect(await screen.findByRole('heading', { name: 'علي حسن' })).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('user page', () => {
  it('offers only the actions the permissions and the rules allow', async () => {
    serve();
    const { unmount } = openAs('/settings/users/u2', manager);
    await screen.findByRole('button', { name: 'Change roles' });
    expect(screen.getByRole('button', { name: 'Deactivate' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Unlock' })).not.toBeInTheDocument(); // not locked
    expect(screen.queryByRole('button', { name: 'Allow all branches' })).not.toBeInTheDocument(); // only for owners
    unmount();

    serve({ ...cashier, roles: [roles[0]], allBranches: true });
    openAs('/settings/users/u2', manager);
    await screen.findByRole('heading', { name: 'علي حسن' });
    for (const name of ['Change roles', 'Deactivate', 'Edit details', 'Reset password']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
  });

  it('offers to reload when somebody else changed the user, then saves on the new version', async () => {
    serve();
    let version = 1;
    api.on('GET /users/u2', () => ({ body: { ...cashier, fullName: version === 1 ? 'Ali' : 'Ali Hassan' }, etag: `"${version}"` }));
    api.on('PATCH /users/u2', ({ headers, body }) =>
      headers.get('If-Match') === '"2"' ? { body: { ...cashier, ...(body as object) }, etag: '"3"' } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } });
    openAs('/settings/users/u2', manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit details' }));
    version = 2;
    const dialog = screen.getByRole('dialog', { name: 'Edit details' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Reload' }));

    await waitFor(() => expect(screen.getByLabelText('Full name')).toHaveValue('Ali Hassan'));
    await userEvent.type(screen.getByLabelText('Full name'), ' Omar');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved. The change applies at once.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Ali Hassan Omar');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('needs a reason to deactivate', async () => {
    serve();
    api.on('POST /users/u2/deactivate', () => ({ status: 204 }));
    openAs('/settings/users/u2', manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Deactivate' }));
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Deactivate' }));
    expect(await within(dialog).findByText('Give a reason of 3 to 500 characters.')).toBeInTheDocument();

    api.on('GET /users/u2', () => ({ body: { ...cashier, status: 'Deactivated' }, etag: '"2"' }));
    await userEvent.type(within(dialog).getByLabelText('Reason'), 'Left the pharmacy');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Deactivate' }));
    expect(await screen.findByRole('button', { name: 'Reactivate' })).toBeInTheDocument();
    expect(api.sent('POST /users/u2/deactivate')[0].body).toEqual({ reason: 'Left the pharmacy' });
  });

  it('keeps a confirmation open with the reason when the server refuses', async () => {
    serve({ ...cashier, allBranches: true, branches: [] });
    api.on('PUT /users/u2/scope', () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { branches: ['IDENTITY.BRANCH_ASSIGNMENT_REQUIRED'] } } }));
    openAs('/settings/users/u2', owner);
    await userEvent.click(await screen.findByRole('button', { name: 'Limit to the assigned branches' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Limit to the assigned branches' }));
    expect(await within(screen.getByRole('dialog')).findByRole('alert')).toHaveTextContent('Choose at least one branch.');
    expect(api.sent('PUT /users/u2/scope')[0].headers.get('If-Match')).toBe('"1"');
  });
});

describe('own account', () => {
  it('lists the sessions, ends another one, and cannot end the current one there', async () => {
    const session = { ipAddress: '10.0.0.1', createdAt: '2026-12-24T08:00:00Z', lastActivityAt: '2026-12-24T09:00:00Z' };
    let sessions = [{ id: 's1', deviceLabel: 'Chrome on Windows', isCurrent: true, ...session }, { id: 's2', deviceLabel: 'Safari on iPhone', isCurrent: false, ...session }];
    api.on('GET /auth/sessions', () => ({ body: sessions }));
    api.on('DELETE /auth/sessions/s2', () => {
      sessions = sessions.slice(0, 1);
      return { status: 204 };
    });
    openAs('/settings/account', {}, 'ar');
    expect(await screen.findByText('Safari على iPhone')).toBeInTheDocument();
    expect(screen.getByText('هذا الجهاز')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'إنهاء الجلسة' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'إنهاء الجلسة' }));
    await waitFor(() => expect(screen.queryByText('Safari على iPhone')).not.toBeInTheDocument());
  });
});

describe('roles', () => {
  it('shows the permissions of a role by area', async () => {
    api.on('GET /roles', () => ({ body: roles }));
    for (const r of roles) api.on(`GET /roles/${r.id}`, () => ({ body: { ...r, permissions: r.id === 'r3' ? ['sales.pos.sell'] : ['identity.users.read'] } }));
    api.on('GET /permissions', () => ({
      body: [
        { module: 'identity', permissions: [{ code: 'identity.users.read', nameEn: 'View users', nameAr: 'عرض المستخدمين' }] },
        { module: 'sales', permissions: [{ code: 'sales.pos.sell', nameEn: 'Sell at the POS', nameAr: 'البيع من نقطة البيع', descriptionEn: 'Complete sales', descriptionAr: 'إتمام البيع' }] },
      ],
    }));
    openAs('/settings/roles', { permissions: reader });
    await userEvent.selectOptions(await screen.findByLabelText('Role'), 'Cashier');
    expect(within(await screen.findByRole('region', { name: 'Sales' })).getByText('Sell at the POS')).toBeInTheDocument();
    expect(screen.getByText('Complete sales')).toBeInTheDocument();
    expect(screen.queryByText('View users')).not.toBeInTheDocument();
  });
});
