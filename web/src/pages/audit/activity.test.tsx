import { fireEvent, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const row = (id: string, statusCode: number) => ({
  id, occurredAt: '2026-12-24T22:30:00Z', branchId: 'b1', userId: 'u2', userName: 'علي حسن', method: 'POST', route: '/api/v1/branches/{branchId}/sales', statusCode, durationMs: 40, correlationId: 'c', ipAddress: '197.32.10.5', userAgent: null,
});

it('shows what users tried to change, with the result, and filters on the server (US-10-06)', async () => {
  api.on('GET /audit/activity', ({ url }) => ({ body: url.searchParams.has('cursor') ? { items: [row('a3', 500)], nextCursor: null } : { items: [row('a1', 201), row('a2', 403)], nextCursor: 'next' } }));
  openAs('/audit/activity', { permissions: ['audit.logs.read'] });

  expect(await screen.findAllByText('POST /branches/{branchId}/sales')).toHaveLength(2);
  expect(screen.getByText('Accepted (201)')).toBeInTheDocument();
  expect(screen.getByText('Refused (403)')).toBeInTheDocument();
  expect(screen.getAllByText('25/12/2026', { exact: false })).toHaveLength(2); // in the time zone of the branch
  await userEvent.click(screen.getByRole('button', { name: 'Show more' }));
  expect(await screen.findByText('Failed (500)')).toBeInTheDocument();

  await userEvent.selectOptions(screen.getByLabelText('Result'), 'Refused');
  fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-12-01' } });
  await waitFor(() => {
    const query = api.sent('GET /audit/activity').at(-1)!.url.searchParams;
    expect([query.get('statusClass'), query.get('from')]).toEqual(['4', '2026-12-01']);
  });
});
