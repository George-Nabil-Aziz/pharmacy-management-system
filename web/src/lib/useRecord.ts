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
 * Nothing else may read the record again: old values in the form together with a new ETag would overwrite the other change.
 * `refresh` is for a page whose open dialogs keep their own copy of the record.
 * Without a path there is no record yet.
 */
export function useRecord<T>(queryKey: QueryKey, path: string | null) {
  const client = useQueryClient();
  const [version, setVersion] = useState(0);
  const { data, error, refetch } = useQuery({ queryKey, queryFn: () => apiFetchWithEtag<T>(path!), gcTime: 0, enabled: path !== null, refetchOnReconnect: false });
  /** When the server does not answer, the form stays as it is. */
  const reload = async () => {
    if ((await refetch()).isSuccess) setVersion((v) => v + 1);
  };
  return {
    query: { data, error, refetch: reload },
    version,
    reload,
    refresh: refetch,
    saved: (record: Versioned<T>) => {
      client.setQueryData(queryKey, record);
      setVersion((v) => v + 1);
    },
  };
}
