import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCan } from '../../auth/session';
import { formatDateTime } from '../../lib/format';
import { useCursorList } from '../../lib/useCursorList';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { NumberLink } from './NumberLink';
import { PATIENTS, useBranchHeader } from './patients';

const OPEN_TYPES = ['ProfileCreated', 'ProfileUpdated', 'ConsentChanged', 'Sale'] as const;
/** Shown only to readers of medical data; the server leaves them out for others. */
const MEDICAL_TYPES = [
  'AllergyRecorded', 'AllergyStatusChanged', 'AllergyAlertAcknowledged', 'ConditionRecorded', 'ConditionStatusChanged', 'NoteAdded', 'PrescriptionRegistered', 'Dispensing', 'PatientMerged',
] as const;

export interface TimelineItem {
  id: string;
  type: (typeof OPEN_TYPES)[number] | (typeof MEDICAL_TYPES)[number];
  occurredAt: string;
  branchId: string | null;
  branchName: string | null;
  userName: string | null;
  /** The number of a document, the code of a merged file or the purpose of a consent. */
  reference: string | null;
  status: string | null;
  linkTarget: string;
  linkId: string;
  /** The code of the file it was written in, when that one was merged into this one. */
  mergedFrom: string | null;
}

/** What happened with a patient, newest first (US-07-12). It names no allergy, condition or medicine. */
export function Timeline({ patientId }: { patientId: string }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const branch = useBranchHeader();
  const canReadMedical = useCan('patients.medical.read');
  const [type, setType] = useState('');
  const events = useCursorList<TimelineItem>([...PATIENTS, 'timeline', patientId], `/patients/${patientId}/timeline`, { limit: 20, types: type }, { ...branch, logged: true });
  return (
    <Section title={t('timeline.title')}>
      <div className="mb-3 max-w-xs">
        <SelectField label={t('timeline.show')} value={type} onChange={(e) => setType(e.target.value)}>
          <option value="">{t('timeline.all')}</option>
          {[...OPEN_TYPES, ...(canReadMedical ? MEDICAL_TYPES : [])].map((value) => (
            <option key={value} value={value}>
              {t(`timeline.types.${value}`)}
            </option>
          ))}
        </SelectField>
      </div>
      <QueryView query={events}>
        {(rows) => (
          <DataTable
            caption={t('timeline.title')}
            rows={rows}
            empty={t('timeline.empty')}
            columns={[
              { header: t('date'), cell: (e) => <bdi>{formatDateTime(e.occurredAt, format)}</bdi> },
              { header: t('timeline.event'), cell: (e) => <Event event={e} /> },
              { header: t('timeline.user'), cell: (e) => <bdi>{e.userName}</bdi> },
              { header: t('history.branch'), cell: (e) => <bdi>{e.branchName}</bdi> },
            ]}
          />
        )}
      </QueryView>
      <LoadMore query={events} />
    </Section>
  );
}

function Event({ event: e }: { event: TimelineItem }) {
  const { t } = useTranslation(['patients', 'sales', 'prescriptions']);
  const pathOf = useEntityPath();
  const document = e.linkTarget === 'Sale' || e.linkTarget === 'Prescription' ? pathOf({ type: e.linkTarget, id: e.linkId }, e.branchId) : null;
  const statusOf: Partial<Record<TimelineItem['type'], (status: string) => string>> = {
    Sale: (s) => t(`sales:statuses.${s}`),
    PrescriptionRegistered: (s) => t(`prescriptions:statuses.${s}`),
    Dispensing: () => t('timeline.reversed'),
    AllergyStatusChanged: () => t('timeline.general'),
    ConsentChanged: (s) => t(`consents.statuses.${s}`),
  };
  return (
    <>
      <span className="font-semibold">{t(`timeline.types.${e.type}`)}</span>
      {e.type === 'ConsentChanged' && <>: {t(`consents.purposes.${e.reference}`)}</>}
      {e.type === 'AllergyAlertAcknowledged' && document && (
        <>
          {' '}
          <NumberLink to={document} number={t('timeline.openSale')} />
        </>
      )}
      {e.reference && e.type !== 'ConsentChanged' && (
        <>
          {' '}
          <NumberLink to={document} number={e.reference} />
        </>
      )}
      {e.status && <span className="text-muted"> · {statusOf[e.type]?.(e.status)}</span>}
      {e.mergedFrom && <span className="block text-sm text-muted">{t('timeline.mergedFrom', { code: `\u2066${e.mergedFrom}\u2069` })}</span>}
    </>
  );
}
