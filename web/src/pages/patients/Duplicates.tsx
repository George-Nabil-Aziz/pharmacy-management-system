import { useRef, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, hasCode } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import type { Patient, PatientListItem } from './patients';

export type Candidate = Omit<PatientListItem, 'status'>;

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

/** The patients who are like the new one, inside the form that creates it. Shows nothing for any other failure. */
export function DuplicateWarning({ failure, busy, onConfirm, action }: { failure: unknown; busy: boolean; onConfirm: () => void; action: (candidate: Candidate) => ReactNode }) {
  const { t } = useTranslation('patients');
  if (!hasCode(failure, 'PATIENTS.POSSIBLE_DUPLICATE')) return null;
  return (
    <div className="space-y-3 rounded-md border border-line p-4">
      <ul className="space-y-3">
        {((failure.extensions.candidates as Candidate[] | undefined) ?? []).map((c) => (
          <li key={c.id} className="flex flex-wrap items-center justify-between gap-2">
            <PersonLine person={c} />
            {action(c)}
          </li>
        ))}
      </ul>
      <p className="text-sm text-muted">{t('duplicates.help')}</p>
      <Button type="submit" variant="secondary" busy={busy} onClick={onConfirm}>
        {t('duplicates.confirm')}
      </Button>
    </div>
  );
}

/** Name, code, masked phone and age: enough to recognize somebody. */
export function PersonLine({ person: p }: { person: Candidate }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  return (
    <span>
      <bdi className="block font-semibold">{p.fullName}</bdi>
      <span className="text-sm text-muted">
        <bdi dir="ltr">{p.patientCode}</bdi> · <bdi dir="ltr">{p.maskedPhone}</bdi>
        {p.ageYears !== null && <> · {t('duplicates.years', { years: formatNumber(p.ageYears, format) })}</>}
      </span>
    </span>
  );
}
