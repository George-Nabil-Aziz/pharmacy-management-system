import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const entry = (id: string, eventCode: string) => ({
  id, eventCode, outcome: 'Succeeded', branchId: 'b1', actorType: 'User', actorName: 'منى عادل', actorActive: true, entityType: 'User', entityId: 'u2', correlationId: 'c-1', occurredAt: '2026-12-24T22:30:00Z',
});

describe('audit log', () => {
  // US-10-04-AC8
  it('filters, loads more, and shows an entry with its changes in the time zone of the branch', async () => {
    api.on('GET /audit/event-types', () => ({ body: [{ code: 'IDENTITY.USER_UPDATED', category: 'Security' }, { code: 'ORG.BRANCH_UPDATED', category: 'Configuration' }] }));
    api.on('GET /audit/logs', ({ url }) =>
      ({ body: url.searchParams.has('cursor') ? { items: [{ ...entry('e2', 'ORG.BRANCH_UPDATED'), actorType: 'System', actorName: null }], nextCursor: null } : { items: [entry('e1', 'IDENTITY.USER_UPDATED')], nextCursor: 'next' } }));
    api.on('GET /audit/logs/e1', () => ({ body: { ipAddress: '197.32.10.5', userAgent: 'Mozilla/5.0', sealStatus: 'Sealed', chainSequence: 7, entry: entry('e1', 'IDENTITY.USER_UPDATED'), changes: { fullName: { before: 'علي', after: 'علي حسن' }, allBranches: { before: false, after: true } } } }));
    openAs('/audit', { permissions: ['audit.logs.read'] }, 'ar');

    await screen.findByRole('button', { name: 'تعديل بيانات مستخدم' });
    expect(document.documentElement).toHaveAttribute('dir', 'rtl');
    expect(screen.getByText(/^25\/12\/2026/)).toBeInTheDocument(); // 22:30 UTC is the next day in Cairo
    expect(api.sent('GET /audit/logs')[0].url.searchParams.get('from')).toMatch(/^\d{4}-\d\d-\d\d$/);

    await userEvent.click(screen.getByRole('button', { name: 'عرض المزيد' }));
    expect(await screen.findByRole('button', { name: 'تعديل بيانات فرع' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'النظام' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'عرض المزيد' })).not.toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('من يوم'), { target: { value: '2026-12-01' } });
    await userEvent.selectOptions(screen.getByLabelText('العملية'), 'تعديل بيانات مستخدم'); // shown by its translated name
    await userEvent.selectOptions(screen.getByLabelText('نوع المنفّذ'), 'المستخدمون');
    await waitFor(() =>
      expect(Object.fromEntries(api.sent('GET /audit/logs').at(-1)!.url.searchParams)).toMatchObject({ from: '2026-12-01', eventCodes: 'IDENTITY.USER_UPDATED', actorType: 'User' }),
    );

    await userEvent.click(await screen.findByRole('button', { name: 'تعديل بيانات مستخدم' }));
    const dialog = within(screen.getByRole('dialog'));
    const name = (await dialog.findByText('الاسم الكامل')).closest('tr')!;
    expect(within(name).getAllByRole('cell').map((c) => c.textContent)).toEqual(['الاسم الكامل', 'علي', 'علي حسن']);
    for (const identifier of ['197.32.10.5', 'c-1', 'u2']) expect(dialog.getByText(identifier)).toHaveAttribute('dir', 'ltr');
    expect(dialog.queryByRole('link')).not.toBeInTheDocument(); // may not open users

    await userEvent.click(dialog.getByRole('button', { name: /كل ما حدث لهذا السجل/ }));
    await waitFor(() => expect(api.sent('GET /audit/logs').at(-1)?.url.searchParams.get('entityId')).toBe('u2'));
  });
});
