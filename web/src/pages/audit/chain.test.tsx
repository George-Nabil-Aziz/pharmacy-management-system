import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const check = { id: 'v1', trigger: 'Scheduled', full: false, requestedBy: null, result: 'Passed', entriesChecked: 1200, firstFailingSequence: null, failureReason: null, startedAt: '2026-12-24T00:30:00Z' };
const page = (items: object[]) => ({ body: { items, page: 1, pageSize: 25, totalCount: items.length } });

it('shows the checks with the reason of a failed one, and starts a check (US-10-03)', async () => {
  api.on('GET /audit/chain', () => ({ body: { lastSequence: 1200, lastHash: 'ab'.repeat(32), lastSealedAt: '2026-12-24T10:00:00Z', unsealed: 3 } }));
  api.on('GET /audit/chain/verifications', () => page([{ ...check, id: 'v2', result: 'Failed', failureReason: 'HashMismatch', firstFailingSequence: 1042 }, check]));
  api.on('POST /audit/chain/verifications', () => ({ status: 409, body: { code: 'AUDIT.VERIFICATION_ALREADY_RUNNING' } }));
  openAs('/audit/chain', { permissions: ['audit.logs.read', 'audit.chain.verify'] });

  expect(await screen.findByText('Entry 1,042 was changed after it was written.')).toBeInTheDocument();
  expect(screen.getByText('ab'.repeat(32))).toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Check now' }));
  expect(await screen.findByText('A check is already running. Its result appears here.')).toBeInTheDocument();
  expect(api.sent('POST /audit/chain/verifications')[0].body).toEqual({ full: true });

  api.on('POST /audit/chain/verifications', () => ({ status: 202, body: check }));
  api.on('GET /audit/chain/verifications', () => page([{ ...check, id: 'v3', result: 'Running' }]));
  await userEvent.click(screen.getByRole('button', { name: 'Check now' }));
  expect(await screen.findByText(/The result appears here in about a minute/)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Check now' })).toBeDisabled();
});

it('knows the name of everybody, also in a pharmacy with more than 100 users', async () => {
  const people = Array.from({ length: 230 }, (_, i) => ({ id: `u${i}`, fullName: `Person ${i}` }));
  api.on('GET /users', ({ url }) => {
    const number = Number(url.searchParams.get('page') ?? 1);
    return { body: { items: people.slice((number - 1) * 100, number * 100), page: number, pageSize: 100, totalCount: people.length } };
  });
  api.on('GET /audit/chain', () => ({ body: { lastSequence: 1, lastHash: null, lastSealedAt: null, unsealed: 0 } }));
  api.on('GET /audit/chain/verifications', () => page([{ ...check, trigger: 'OnDemand', requestedBy: 'u229' }]));
  openAs('/audit/chain', { permissions: ['audit.logs.read', 'audit.chain.verify', 'identity.users.read'] });
  expect(await screen.findByText('Person 229')).toBeInTheDocument();
});
