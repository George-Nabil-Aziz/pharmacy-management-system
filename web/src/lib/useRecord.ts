import { useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { useState } from 'react';
import { apiFetchWithEtag } from '../api/client';

export interface Versioned<T> {
  data: T;
  etag: string | null;
}

/**
 * A record that is edited with its ETag. Give the form `key={version}`: it starts again from the newest values after a
 * save (`saved`) and when the user reloads after somebody else's change (`reload`), but never while they are typing.
 * Without a path there is no record yet.
 */
export function useRecord<T>(queryKey: QueryKey, path: string | null) {
  const client = useQueryClient();
  const [version, setVersion] = useState(0);
  const query = useQuery({ queryKey, queryFn: () => apiFetchWithEtag<T>(path!), gcTime: 0, enabled: path !== null });
  return {
    query,
    version,
    reload: async () => {
      await query.refetch();
      setVersion((v) => v + 1);
    },
    saved: (record: Versioned<T>) => {
      client.setQueryData(queryKey, record);
      setVersion((v) => v + 1);
    },
  };
}
