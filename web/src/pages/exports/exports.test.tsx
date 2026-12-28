import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { FileExport } from './exports';

stubApi();

const ready: FileExport = {
  id: 'e1', kind: 'report', branchId: 'b1', status: 'Completed', fileName: 'profit.csv', rowCount: 12000, sizeBytes: 900, failureCode: null,
  requestedAt: '2026-12-28T08:00:00Z', completedAt: '2026-12-28T08:01:00Z', expiresAt: '2026-12-29T08:01:00Z',
};
const list = (...items: FileExport[]) => api.on('GET /exports', () => ({ body: { items } }));

// US-09-19-AC1
it('lists the files of the user and downloads one that is ready', async () => {
  URL.createObjectURL = vi.fn(() => 'blob:file');
  URL.revokeObjectURL = vi.fn();
  let name = '';
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    name = this.download;
  });
  list(ready, { ...ready, id: 'e2', status: 'Failed', fileName: null, rowCount: null, expiresAt: null, failureCode: 'EXPORTS.PERMISSION_REVOKED' }, { ...ready, id: 'e3', status: 'Running', fileName: null, rowCount: null, expiresAt: null });
  api.on('GET /exports/e1/file', () => ({ body: 'x' }));
  openAs('/exports');
  const rows = within(await screen.findByRole('table', { name: 'My files' })).getAllByRole('row');
  expect(rows[1]).toHaveTextContent('Ready');
  expect(rows[1]).toHaveTextContent('12,000');
  expect(rows[2]).toHaveTextContent('You no longer have permission for this file.');
  expect(rows[3]).toHaveTextContent('Being made');
  expect(screen.getAllByRole('button', { name: /^Download/ })).toHaveLength(1);
  await userEvent.click(screen.getByRole('button', { name: 'Download profit.csv' }));
  await waitFor(() => expect(name).toBe('profit.csv'));
  click.mockRestore();
});

it('explains in Arabic when a file has expired in the meantime', async () => {
  list(ready);
  api.on('GET /exports/e1/file', () => ({ status: 410, body: { code: 'EXPORTS.EXPIRED' } }));
  openAs('/exports', {}, 'ar');
  await userEvent.click(await screen.findByRole('button', { name: 'تنزيل profit.csv' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('انتهت مدة الملف');
});
