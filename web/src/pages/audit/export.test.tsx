import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

it('asks for a file of the present search, only with the permission (US-10-05)', async () => {
  api.on('GET /audit/event-types', () => ({ body: [{ code: 'IDENTITY.USER_UPDATED', category: 'Security' }] }));
  api.on('GET /audit/logs', () => ({ body: { items: [], nextCursor: null } }));
  api.on('POST /audit/exports', () => ({ status: 422, body: { code: 'AUDIT.EXPORT_TOO_LARGE' } }));
  const { unmount } = openAs('/audit', { permissions: ['audit.logs.read'] });
  await screen.findByRole('heading', { name: 'Audit log' });
  expect(screen.queryByRole('button', { name: 'Save as a file' })).not.toBeInTheDocument();
  unmount();

  openAs('/audit?from=2026-10-01&to=2026-10-31&eventCodes=IDENTITY.USER_UPDATED', { permissions: ['audit.logs.read', 'audit.logs.export'] });
  await userEvent.click(await screen.findByRole('button', { name: 'Save as a file' }));
  const dialog = within(screen.getByRole('dialog'));
  await userEvent.click(dialog.getByRole('button', { name: 'Make the file' }));
  expect(await dialog.findByText(/More than one million events match/)).toBeInTheDocument();
  expect(api.sent('POST /audit/exports')[0].body).toEqual({ format: 'csv', filter: { from: '2026-10-01', to: '2026-10-31', eventCodes: ['IDENTITY.USER_UPDATED'] } });

  api.on('POST /audit/exports', () => ({ status: 202, body: { id: 'e1', kind: 'auditLog', status: 'Queued' } }));
  await userEvent.click(dialog.getByRole('button', { name: 'Make the file' }));
  expect(await screen.findByRole('link', { name: 'Open my files' })).toHaveAttribute('href', '/exports');
});
