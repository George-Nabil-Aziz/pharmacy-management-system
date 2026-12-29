import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const REPORT = 'GET /audit/reports/suspicious-activity';
const voids = { id: 'f1', businessDate: '2026-11-08', rule: 'ExcessiveVoids', branchId: 'b1', userId: 'u2', userName: 'Ali Samir', count: 4, threshold: 3, auditLogIds: ['a1', 'a2'], times: ['2026-11-08T10:00:00Z', '2026-11-08T11:00:00Z'] };
const night = { ...voids, id: 'f2', rule: 'AfterHoursLogin', count: 1, threshold: null, auditLogIds: [], times: ['2026-11-08T21:40:00Z'] };
const entry = { id: 'a1', eventCode: 'SALES.SALE_VOIDED', outcome: 'Succeeded', branchId: 'b1', actorType: 'User', actorName: 'Mona', actorActive: true, entityType: 'Sale', entityId: 's1', correlationId: 'c-1', occurredAt: '2026-11-08T10:00:00Z' };

// US-10-07-AC1, AC3
it('shows what was found, and opens the audit entries behind it', async () => {
  api.on(REPORT, () => ({ body: { evaluatedUntil: '2026-11-08', items: [voids, night] } }));
  api.on('GET /audit/logs/a1', () => ({ body: { entry, changes: {}, ipAddress: null, userAgent: null, sealStatus: 'Sealed', chainSequence: 1 } }));
  openAs('/audit/suspicious', { permissions: ['audit.reports.read', 'audit.logs.read'] });
  const rows = within(await screen.findByRole('table', { name: 'Suspicious activity' })).getAllByRole('row');
  expect(rows[1]).toHaveTextContent('4 (more than 3)');
  expect(screen.getByText(/Checked up to 08\/11\/2026/)).toBeInTheDocument();
  await userEvent.click(within(rows[1]).getByRole('button'));
  expect(within(screen.getByRole('dialog')).getAllByRole('button', { name: /08\/11\/2026/ })).toHaveLength(2);
  await userEvent.click(within(screen.getByRole('dialog')).getAllByRole('button')[0]);
  expect(await within(screen.getByRole('dialog')).findByText('Sale voided')).toBeInTheDocument();
  await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Close' }));
  await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Close' }));

  await userEvent.click(within(rows[2]).getByRole('button'));
  expect(within(screen.getByRole('dialog')).getByText(/08\/11\/2026/)).toHaveTextContent('11:40');
  expect(within(screen.getByRole('dialog')).getByText(/sign-in history of the user/)).toBeInTheDocument();
});

// US-10-07-AC4
it('is empty and in Arabic before the first night', async () => {
  api.on(REPORT, () => ({ body: { evaluatedUntil: null, items: [] } }));
  openAs('/audit/suspicious', { permissions: ['audit.reports.read'] }, 'ar');
  expect(await screen.findByText('لم يُفحص أي يوم بعد. يبدأ الفحص الليلة.')).toBeInTheDocument();
});
