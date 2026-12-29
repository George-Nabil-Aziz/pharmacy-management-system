import { useQuery, useQueryClient } from '@tanstack/react-query';
import { apiFetch } from '../../api/client';
import type { PrescriptionAlert, PrescriptionAlerts } from './alerts';
import { prescriptionKey, type Prescription } from './prescriptions';

/** The allergies that concern the prescription. Every reading is logged, so it is read again only when patient or medicines change. */
export function useAlerts(path: string, p: Prescription) {
  const queries = useQueryClient();
  const queryKey = [...prescriptionKey(p.branchId, p.id), 'alerts', p.patientId, p.items.map((i) => i.medicineId)];
  const query = useQuery({ queryKey, queryFn: () => apiFetch<PrescriptionAlerts>(`${path}/alerts`), staleTime: Infinity, gcTime: 0, retry: false });
  return {
    query,
    open: query.data?.alerts.filter((a) => !a.acknowledgement) ?? [],
    /** The answer has all alerts, so they are not read again. */
    acknowledge: async (alert: PrescriptionAlert, reason: string) => {
      const body = { alertType: 'Allergy', alertKey: alert.alertKey, itemId: alert.itemId, reason };
      queries.setQueryData(queryKey, await apiFetch<PrescriptionAlerts>(`${path}/alert-overrides`, { method: 'POST', body }));
    },
  };
}
