import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const PAGE = '/settings/operations';
const owner = { permissions: ['settings.operations.read', 'settings.operations.manage'] };
const good = { id: 'k1', startedAt: '2026-12-29T08:00:00Z', finishedAt: '2026-12-29T08:00:20Z', status: 'Succeeded', label: 'pharmacy-20261229-100000', sizeBytes: 5242880, problem: null };
const backups = { lastSuccessful: good, latestRuns: [good], everyMinutes: 10, isOverdue: false, wal: { isArchiving: false, lagSeconds: null, isLate: false }, lastPassedDrillAt: '2026-12-20T08:00:00Z', isDrillOverdue: false };
const job = { id: 'platform.send-emails', name: 'platform.send-emails', intervalSeconds: 30, lastStatus: 'Succeeded', lastStartedAt: '2026-12-29T08:00:00Z', lastDurationMs: 1200, nextRunAt: '2026-12-29T08:00:30Z', failuresLast24Hours: 0, consecutiveFailures: 0, retryRequested: false, canRetry: false, lastFailure: null as object | null };
const failed = { ...job, id: 'inventory.nightly', name: 'inventory.nightly', intervalSeconds: 1800, lastStatus: 'Failed', failuresLast24Hours: 3, canRetry: true, lastFailure: { id: 'f1', startedAt: '2026-12-29T08:00:00Z', error: 'The disk is full' } };

beforeEach(() => {
  api.on('GET /platform/health', () => ({ body: { status: 'Healthy', version: '1.4.0', dependencies: [{ name: 'database', status: 'Healthy', latencyMs: 3, version: '17.4' }, { name: 'malwareScanner', status: 'NotConfigured', latencyMs: 0, version: null }] } }));
  api.on('GET /platform/backups', () => ({ body: backups }));
  api.on('GET /platform/restore-drills', () => ({ body: { items: [], page: 1, pageSize: 10, totalCount: 0 } }));
  api.on('GET /platform/jobs', () => ({ body: { items: [job, failed] } }));
});

// US-10-24-AC1
it('shows health, backups and jobs, and starts a failed job again', async () => {
  api.on('POST /platform/jobs/runs/f1/retry', () => {
    api.on('GET /platform/jobs', () => ({ body: { items: [job, { ...failed, canRetry: false, retryRequested: true }] } }));
    return { status: 202 };
  });
  openAs(PAGE, owner);
  const health = await screen.findByRole('region', { name: 'The system now' });
  expect(await within(health).findByText('17.4')).toBeInTheDocument();
  expect(within(health).getByText('Not set up')).toBeInTheDocument();
  const copies = screen.getByRole('region', { name: 'Backups' });
  expect(await within(copies).findByText('Not used: a restore goes back to the time of a backup')).toBeInTheDocument();
  expect(within(copies).getAllByText('5 MB')).toHaveLength(2);
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();

  const jobs = screen.getByRole('region', { name: 'Automatic jobs' });
  expect(await within(jobs).findByText('The disk is full')).toBeInTheDocument();
  expect(within(jobs).getAllByRole('button')).toHaveLength(1);
  await userEvent.click(within(jobs).getByRole('button', { name: 'Run again: Nightly check of the stock' }));
  expect(await within(jobs).findByText('Runs within half a minute')).toBeInTheDocument();
});

// US-10-24-AC1, FR-10-054
it('warns about old backups and missing drills, and records a drill', async () => {
  api.on('GET /platform/backups', () => ({ body: { ...backups, isOverdue: true, isDrillOverdue: true } }));
  api.on('POST /platform/restore-drills', () => ({ status: 201, body: {} }));
  openAs(PAGE, owner, 'ar');
  expect(await screen.findByRole('alert')).toHaveTextContent('آخر نسخة احتياطية ناجحة قديمة');
  expect(screen.getByText('لم تُسجّل تجربة استرجاع ناجحة خلال آخر 35 يومًا.')).toBeInTheDocument();

  await userEvent.click(screen.getByRole('button', { name: 'تسجيل تجربة' }));
  const dialog = screen.getByRole('dialog');
  await userEvent.click(within(dialog).getByRole('button', { name: 'حفظ' }));
  expect(api.sent('POST /platform/restore-drills')).toHaveLength(0); // US-10-24-AC2: nothing was filled in
  await userEvent.type(within(dialog).getByLabelText('وقت التجربة'), '2026-12-29T10:00');
  await userEvent.type(within(dialog).getByLabelText('النسخة المستخدمة'), '2026-12-28T22:30');
  await userEvent.type(within(dialog).getByLabelText('مكان التجربة'), 'اللابتوب القديم');
  await userEvent.type(within(dialog).getByLabelText('المدة بالدقائق'), '٤٥');
  await userEvent.click(within(dialog).getByRole('button', { name: 'حفظ' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  expect(api.sent('POST /platform/restore-drills')[0].body).toEqual({
    performedAt: new Date('2026-12-29T10:00').toISOString(), backupUsedAt: new Date('2026-12-28T22:30').toISOString(), targetEnvironment: 'اللابتوب القديم', measuredRtoMinutes: 45, result: 'Passed', notes: null,
  });
});

// US-10-24-AC3
it('offers a reader nothing to change', async () => {
  openAs(PAGE, { permissions: ['settings.operations.read'] });
  expect(await screen.findByText('The disk is full')).toBeInTheDocument();
  expect(within(screen.getByRole('main')).queryByRole('button', { name: /Run again|Record/ })).not.toBeInTheDocument();
});
