import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { hasCode } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import type { PatientListItem } from './patients';

/** The patients who are like the new one, inside the form that creates it. Shows nothing for any other failure. */
export function DuplicateWarning({ failure, busy, onConfirm, action }: { failure: unknown; busy: boolean; onConfirm: () => void; action: (candidate: PatientListItem) => ReactNode }) {
  const { t } = useTranslation('patients');
  if (!hasCode(failure, 'PATIENTS.POSSIBLE_DUPLICATE')) return null;
  const candidates = (failure.extensions.candidates as PatientListItem[] | undefined) ?? [];
  return (
    <div className="space-y-3 rounded-md border border-line p-4">
      <ul className="space-y-3">
        {candidates.map((c) => (
          <li key={c.id} className="flex flex-wrap items-center justify-between gap-2">
            <PersonLine person={c} />
            {action(c)}
          </li>
        ))}
      </ul>
      <p className="text-sm text-muted">{t(failure.extensions.candidatesHidden ? 'duplicates.hidden' : 'duplicates.help')}</p>
      {/* Not a submit button: Enter in a field would press the first one of the form. */}
      <Button variant="secondary" busy={busy} onClick={onConfirm}>
        {t('duplicates.confirm')}
      </Button>
    </div>
  );
}

/** Name, code, masked phone and age: enough to recognize somebody. */
export function PersonLine({ person: p }: { person: PatientListItem }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  return (
    <span>
      <bdi className="block font-semibold">{p.fullName}</bdi>
      <span className="text-sm text-muted">
        <bdi dir="ltr">{p.patientCode}</bdi> · <bdi dir="ltr">{p.maskedPhone}</bdi>
        {p.ageYears !== null && <> · {t('duplicates.years', { years: formatNumber(p.ageYears, format) })}</>}
      </span>
      {p.status === 'Inactive' && <span className="block text-sm text-warning">{t('duplicates.inactive')}</span>}
    </span>
  );
}
