import { QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, it } from 'vitest';
import { createQueryClient } from '../api/queryClient';
import { api, stubApi } from '../test/app';
import { useRecord } from './useRecord';

stubApi();

async function open() {
  api.on('GET /things/1', () => ({ body: { name: 'old' }, etag: '"1"' }));
  const client = createQueryClient();
  client.setDefaultOptions({ queries: { ...client.getDefaultOptions().queries, staleTime: 0 } }); // as after 30 seconds
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={client}>{children}</QueryClientProvider>;
  const { result } = renderHook(() => useRecord<{ name: string }>(['thing'], '/things/1'), { wrapper });
  await waitFor(() => expect(result.current.query.data?.etag).toBe('"1"'));
  api.on('GET /things/1', () => ({ body: { name: 'new' }, etag: '"2"' }));
  return result;
}

// The form keeps its old values then, and with a new ETag it would overwrite somebody else's change (FR-10-040: 412).
it('does not read the record again behind the form when the network comes back', async () => {
  const record = await open();
  act(() => void window.dispatchEvent(new Event('offline')));
  act(() => void window.dispatchEvent(new Event('online')));
  await act(() => new Promise((resolve) => setTimeout(resolve, 50)));
  expect(record.current.query.data?.etag).toBe('"1"');
  expect(api.sent('GET /things/1')).toHaveLength(1);
});

it('starts the form again only when the newest record is there', async () => {
  const record = await open();
  api.on('GET /things/1', () => ({ status: 403, body: { code: 'IDENTITY.PERMISSION_DENIED' } }));
  await act(() => record.current.reload());
  expect(record.current.version).toBe(0);
  expect(record.current.query.data?.etag).toBe('"1"');

  api.on('GET /things/1', () => ({ body: { name: 'new' }, etag: '"2"' }));
  await act(async () => void (await record.current.query.refetch())); // "try again", which QueryView offers after the failure
  await waitFor(() => expect(record.current.query.data?.etag).toBe('"2"'));
  expect(record.current.version).toBe(1);
});
