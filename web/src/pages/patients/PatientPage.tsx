import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useParams } from 'react-router';
import { apiFetchWithEtag } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { OnDemand } from '../../ui/OnDemand';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import { PatientPrescriptions } from '../prescriptions/PatientPrescriptions';
import { AccessLog } from './AccessLog';
import { Allergies } from './Allergies';
import { Conditions } from './Conditions';
import { Consents } from './Consents';
import { DataRequests } from './DataRequests';
import { MedicationHistory } from './MedicationHistory';
import { MergedRecords } from './MergedRecords';
import { NationalId } from './NationalId';
import { Notes } from './Notes';
import { PATIENTS, REASON, type Patient } from './patients';
import { PurchaseHistory } from './PurchaseHistory';
import { Timeline } from './Timeline';

/** One patient: details, consents and, when asked for, medical data and who saw it (US-07-01…05). */
export function PatientPage() {
  const { patientId } = useParams() as { patientId: string };
  const { query, saved, reload } = useRecord<Patient>([...PATIENTS, 'detail', patientId], `/patients/${patientId}`);
  return (
    <QueryView query={query}>
      {({ data }) =>
        // Links in old sales, prescriptions and bookmarks: the whole person is in the file that remains.
        data.mergedInto ? <Navigate to={`/patients/${data.mergedInto.id}`} replace state={{ message: 'openedMerged' }} /> : <PatientView key={patientId} patient={data} onSaved={saved} onReload={reload} />
      }
    </QueryView>
  );
}

const TONES = { Active: 'good', Inactive: 'danger', Merged: 'neutral', Anonymized: 'neutral' } as const;

function PatientView({ patient: p, onSaved, onReload }: { patient: Patient; onSaved: (patient: Versioned<Patient>) => void; onReload: () => Promise<unknown> }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const [canManage, canReadMedical, canReadLog] = [useCan('patients.profiles.manage'), useCan('patients.medical.read'), useCan('patients.access-logs.read')];
  const canMerge = useCan('patients.profiles.merge');
  const [canReadPrescriptions, canReadSales] = [useCan('prescriptions.prescriptions.read'), useCan('sales.sales.read')];
  const [open, setOpen] = useState<'deactivate' | 'reactivate' | null>(null);
  const [message, setMessage] = useState(useHistoryMessage());
  const active = p.status === 'Active';
  const [living, path] = [active || p.status === 'Inactive', `/patients/${p.id}`];
  const editable = canManage && living;
  const change = async (action: 'deactivate' | 'reactivate', body?: unknown) => {
    onSaved(await apiFetchWithEtag<Patient>(`${path}/${action}`, { method: 'POST', body }));
    setOpen(null);
    setMessage(null);
  };
  const birth = p.dateOfBirth ? formatDate(p.dateOfBirth, format) : p.birthYear ? t('yearOnly', { year: new Intl.NumberFormat('en', { useGrouping: false }).format(p.birthYear) }) : null;

  return (
    <>
      <PageHeader title={p.status === 'Anonymized' ? t('anonymizedPatient') : p.fullName} description={<Badge tone={TONES[p.status]}>{t(`statuses.${p.status}`)}</Badge>}>
        {canMerge && living && (
          <ButtonLink to={`${path}/merge`} variant="secondary">
            {t('merge.open')}
          </ButtonLink>
        )}
        {editable && (
          <>
            <ButtonLink to={`${path}/edit`} variant="secondary">
              {t('edit')}
            </ButtonLink>
            <Button variant={active ? 'danger' : 'secondary'} onClick={() => setOpen(active ? 'deactivate' : 'reactivate')}>
              {t(active ? 'common:deactivate' : 'common:reactivate')}
            </Button>
          </>
        )}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        {message && <Alert>{t(`messages.${message}`)}</Alert>}
        {p.status === 'Anonymized' && <Alert>{t('anonymizedSince', { date: p.anonymizedAt ? formatDateTime(p.anonymizedAt, format) : '' })}</Alert>}
        {p.status === 'Inactive' && (
          <Alert tone="warning">
            {t('inactiveSince', { date: p.deactivatedAt ? formatDateTime(p.deactivatedAt, format) : '' })} <bdi>{p.deactivationReason}</bdi>
          </Alert>
        )}
      </div>
      <Section title={t('details')}>
        <Facts
          items={[
            { label: t('patientCode'), value: <bdi dir="ltr">{p.patientCode}</bdi> },
            { label: t('mobilePhone'), value: p.mobilePhone ? <bdi dir="ltr">{p.mobilePhone}</bdi> : t('notRecorded') },
            { label: t('birth'), value: birth ? <bdi>{birth}</bdi> : t('notRecorded') },
            { label: t('age'), value: p.ageYears === null ? t('notRecorded') : formatNumber(p.ageYears, format) },
            { label: t('gender'), value: p.gender ? t(`genders.${p.gender}`) : t('notRecorded') },
            { label: t('email'), value: p.email ? <bdi dir="ltr">{p.email}</bdi> : t('notRecorded') },
            { label: t('addressLine'), value: p.addressLine ? <bdi>{p.addressLine}</bdi> : t('notRecorded') },
            ...(p.nationalIdMasked ? [{ label: t('nationalId'), value: <NationalId patientId={p.id} masked={p.nationalIdMasked} /> }] : []),
          ]}
        />
      </Section>
      {p.mergedRecords && <MergedRecords records={p.mergedRecords} />}
      <Consents patientId={p.id} canRecord={canManage && active} />
      <OnDemand title={t('timeline.title')} help={t(canReadMedical ? 'timeline.helpLogged' : 'timeline.help')} openLabel={t('timeline.open')}>
        <Timeline patientId={p.id} />
      </OnDemand>
      {canReadSales && <PurchaseHistory patientId={p.id} />}
      {canReadMedical && (
        <>
          <OnDemand title={t('allergies.title')} help={t('logged')} openLabel={t('allergies.open')}>
            <Allergies patientId={p.id} active={active} />
          </OnDemand>
          <OnDemand title={t('conditions.title')} help={t('logged')} openLabel={t('conditions.open')}>
            <Conditions patientId={p.id} active={active} />
          </OnDemand>
          <OnDemand title={t('notes.title')} help={t('logged')} openLabel={t('notes.open')}>
            <Notes patientId={p.id} active={active} />
          </OnDemand>
          <OnDemand title={t('history.medications')} help={t('logged')} openLabel={t('history.openMedications')}>
            <MedicationHistory patientId={p.id} />
          </OnDemand>
          {canReadPrescriptions && (
            <OnDemand title={t('history.prescriptions')} help={t('logged')} openLabel={t('history.openPrescriptions')}>
              <PatientPrescriptions patientId={p.id} />
            </OnDemand>
          )}
        </>
      )}
      <DataRequests patient={p} onAnonymized={onReload} />
      {canReadLog && (
        <OnDemand title={t('accessLog.title')} help={t('accessLog.help')} openLabel={t('accessLog.open')}>
          <AccessLog patientId={p.id} />
        </OnDemand>
      )}
      {open === 'deactivate' && (
        <ReasonDialog title={t('deactivate')} submitLabel={t('common:deactivate')} rule={REASON} danger onClose={() => setOpen(null)} onSubmit={(reason) => change('deactivate', { reason })}>
          <p>{t('deactivateHelp')}</p>
        </ReasonDialog>
      )}
      {open === 'reactivate' && (
        <ConfirmDialog title={t('common:reactivate')} confirmLabel={t('common:reactivate')} onClose={() => setOpen(null)} onConfirm={() => change('reactivate')}>
          <p>{t('reactivateHelp')}</p>
        </ConfirmDialog>
      )}
    </>
  );
}
