import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { apiFetch, withQuery } from '../../api/client';
import { PATIENTS, useBranchHeader } from './patients';

/** Medical data of a patient, for example `conditions`. The server records every reading, so it is read again only after a change. */
export function useMedicalData<T>(patientId: string, part: string, params: Record<string, string | number> = {}) {
  const branch = useBranchHeader();
  return useQuery({
    queryKey: [...PATIENTS, part, patientId, params],
    queryFn: () => apiFetch<T>(withQuery(`/patients/${patientId}/${part}`, params), branch),
    staleTime: Infinity,
    gcTime: 0, // medical data leaves the memory with the page
    refetchOnReconnect: false,
    placeholderData: keepPreviousData,
  });
}
