import { useQuery } from '@tanstack/react-query';
import { apiFetch } from '../../api/client';
import type { Attachment, Prescription } from './prescriptions';

/**
 * While a file waits for its malware scan, asks every ten seconds for the list of files, and reads the prescription again when a
 * verdict is there. Only the list is asked, because every reading of the prescription is logged as access to medical data.
 */
export function useScanProgress(path: string, prescription: Prescription | undefined, onVerdict: () => Promise<unknown>) {
  const waiting = prescription?.attachments.filter((a) => a.scanStatus === 'Pending').map((a) => a.attachmentId) ?? [];
  useQuery({
    queryKey: ['prescription-scan', path, waiting],
    queryFn: async () => {
      const files = await apiFetch<Attachment[]>(`${path}/attachments`);
      if (waiting.some((id) => files.find((f) => f.attachmentId === id)?.scanStatus !== 'Pending')) await onVerdict();
      return null;
    },
    enabled: waiting.length > 0,
    refetchInterval: 10_000,
    gcTime: 0,
  });
}
