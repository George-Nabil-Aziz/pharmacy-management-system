import { useMutation, useQuery } from '@tanstack/react-query';
import { apiFetch } from '../../api/client';
import { apiFetchBlob } from '../../api/files';
import { saveFile } from '../../lib/saveFile';

/** The kinds of files the server makes in the background (IFileExportKind.Kind); each has a name in the exports file. */
export const EXPORT_KINDS = ['report', 'auditLog', 'medicines', 'patientData'] as const;
export const EXPORT_STATUSES = ['Queued', 'Running', 'Completed', 'Failed', 'Expired'] as const;

/** Also the answer of every endpoint that asks for a file. */
export interface FileExport {
  id: string;
  kind: string;
  branchId: string | null;
  status: (typeof EXPORT_STATUSES)[number];
  fileName: string | null;
  rowCount: number | null;
  sizeBytes: number | null;
  /** An error code, only when it failed. */
  failureCode: string | null;
  requestedAt: string;
  completedAt: string | null;
  expiresAt: string | null;
}

export const EXPORTS = ['org', 'exports'];

const isOpen = (e: FileExport) => e.status === 'Queued' || e.status === 'Running';

/** The files of the user; asked again every 5 seconds while one of them is being made. */
export function useExports() {
  return useQuery({
    queryKey: EXPORTS,
    queryFn: () => apiFetch<{ items: FileExport[] }>('/exports'),
    staleTime: 0,
    refetchInterval: (query) => (query.state.data?.items.some(isOpen) ? 5_000 : false),
  });
}

export function useDownload() {
  return useMutation({ mutationFn: async (e: FileExport) => saveFile(await apiFetchBlob(`/exports/${e.id}/file`), e.fileName!) });
}
