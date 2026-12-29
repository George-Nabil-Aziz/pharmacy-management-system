import { useRef } from 'react';
import { apiFetch, hasCode } from '../../api/client';
import type { Patient } from './patients';

/**
 * Creates a patient. After the warning about a patient like this one, `confirm` lets the next request say that it is somebody else, but
 * only with the values that the warning was about: another phone may belong to another patient (US-07-14).
 */
export function useNewPatient() {
  const warned = useRef<string>(undefined);
  const confirmed = useRef<string>(undefined);
  return {
    confirm: () => {
      confirmed.current = warned.current;
    },
    create: async (values: object): Promise<Patient> => {
      const text = JSON.stringify(values);
      try {
        return await apiFetch<Patient>('/patients', { method: 'POST', body: confirmed.current === text ? { ...values, confirmNotDuplicate: true } : values });
      } catch (error) {
        if (hasCode(error, 'PATIENTS.POSSIBLE_DUPLICATE')) warned.current = text;
        throw error;
      }
    },
  };
}
