import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { formatDateTime } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { SelectField, TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { PATIENTS, useBranchHeader } from './patients';

const PURPOSES = ['MedicalDataStorage', 'Notifications'] as const;
const METHODS = ['Verbal', 'Written', 'Electronic'] as const;
type Purpose = (typeof PURPOSES)[number];
type Status = 'Granted' | 'Withdrawn';

interface ConsentHistory {
  /** Null when the patient was never asked. */
  effective: Record<Purpose, Status | null>;
  items: { id: string; purpose: Purpose; status: Status; method: (typeof METHODS)[number]; note: string | null; recordedByName: string; recordedAt: string }[];
}

/** What the patient agreed to, and every change of it (US-07-03). */
export function Consents({ patientId, canRecord }: { patientId: string; canRecord: boolean }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const [recording, setRecording] = useState<{ purpose: Purpose; status: Status } | null>(null);
  const consents = useQuery({ queryKey: [...PATIENTS, 'consents', patientId], queryFn: () => apiFetch<ConsentHistory>(`/patients/${patientId}/consents`), staleTime: 0 });
  return (
    <Section title={t('consents.title')}>
      <QueryView query={consents}>
        {({ effective, items }) => (
          <div className="space-y-4">
            <ul className="divide-y divide-line rounded-md border border-line bg-surface">
              {PURPOSES.map((purpose) => {
                const status = effective[purpose];
                const next = status === 'Granted' ? 'Withdrawn' : 'Granted';
                return (
                  <li key={purpose} className="flex flex-wrap items-center gap-3 p-4">
                    <span className="me-auto">{t(`consents.purposes.${purpose}`)}</span>
                    <Badge tone={status === 'Granted' ? 'good' : 'warning'}>{t(`consents.statuses.${status ?? 'NotAsked'}`)}</Badge>
                    {canRecord && (
                      <Button variant="secondary" aria-label={`${t(`consents.record.${next}`)}: ${t(`consents.purposes.${purpose}`)}`} onClick={() => setRecording({ purpose, status: next })}>
                        {t(`consents.record.${next}`)}
                      </Button>
                    )}
                  </li>
                );
              })}
            </ul>
            {items.length > 0 && (
              <DataTable
                caption={t('consents.history')}
                rows={items.toReversed()}
                empty=""
                columns={[
                  { header: t('date'), cell: (c) => <bdi>{formatDateTime(c.recordedAt, format)}</bdi> },
                  { header: t('consents.purpose'), cell: (c) => t(`consents.purposes.${c.purpose}`) },
                  { header: t('common:status'), cell: (c) => t(`consents.statuses.${c.status}`) },
                  { header: t('consents.method'), cell: (c) => t(`consents.methods.${c.method}`) },
                  { header: t('note'), cell: (c) => <bdi>{c.note}</bdi> },
                  { header: t('recordedBy'), cell: (c) => <bdi>{c.recordedByName}</bdi> },
                ]}
              />
            )}
          </div>
        )}
      </QueryView>
      {recording && <ConsentDialog patientId={patientId} {...recording} onSaved={consents.refetch} onClose={() => setRecording(null)} />}
    </Section>
  );
}

const schema = z.object({ method: z.enum(METHODS), note: z.string() });

function ConsentDialog({ patientId, purpose, status, onSaved, onClose }: { patientId: string; purpose: Purpose; status: Status; onSaved: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const { field, onSubmit, failure, busy } = useApiForm(schema, { method: 'Verbal', note: '' }, async (values) => {
    await apiFetch(`/patients/${patientId}/consents`, { method: 'POST', body: { purpose, status, ...values }, ...branch });
    onClose();
    await onSaved();
  });
  return (
    <FormDialog title={t(`consents.record.${status}`)} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} danger={status === 'Withdrawn'}>
      <p className="font-medium">{t(`consents.purposes.${purpose}`)}</p>
      <p>{t(`consents.help.${purpose}.${status}`)}</p>
      <SelectField label={t('consents.method')} {...field('method')}>
        {METHODS.map((m) => (
          <option key={m} value={m}>
            {t(`consents.methods.${m}`)}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('note')} maxLength={500} {...field('note')} />
    </FormDialog>
  );
}
