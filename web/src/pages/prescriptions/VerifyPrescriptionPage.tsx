import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { apiFetchWithEtag, hasCode } from '../../api/client';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { AlertsSection } from './AlertsSection';
import { AttachmentViewer } from './AttachmentViewer';
import { Check } from './Check';
import { PrescriptionFacts } from './PrescriptionFacts';
import { isViewable, prescriptionKey, prescriptionsPage, prescriptionsPath, type Prescription, type PrescriptionItem } from './prescriptions';
import { useAlerts } from './useAlerts';
import { useAttachmentName } from './useAttachmentName';
import { useScanProgress } from './useScanProgress';
import { VerifyItem } from './VerifyItem';

/** The pharmacist compares the picture with the items and confirms each of them (US-08-08). */
export function VerifyPrescriptionPage() {
  const { t } = useTranslation('prescriptions');
  const { branchId, prescriptionId } = useParams() as { branchId: string; prescriptionId: string };
  const path = `${prescriptionsPath(branchId)}/${prescriptionId}`;
  const page = `${prescriptionsPage(branchId)}/${prescriptionId}`;
  const { query, reload, refresh, saved } = useRecord<Prescription>(prescriptionKey(branchId, prescriptionId), path);
  useScanProgress(path, query.data?.data, refresh);
  return (
    <QueryView query={query}>
      {(record) => (
        <>
          <PageHeader title={t('verify.title', { number: record.data.number })}>
            <ButtonLink to={page} variant="secondary">
              {t('verify.back')}
            </ButtonLink>
          </PageHeader>
          <Section title={t('details')}>
            <PrescriptionFacts prescription={record.data} />
          </Section>
          <div className="grid items-start gap-x-6 lg:grid-cols-2">
            <div className="min-w-0 lg:sticky lg:top-4">
              <Pictures path={path} prescription={record.data} />
            </div>
            <div className="min-w-0">
              {record.data.status === 'PendingVerification' ? (
                <Verification path={path} page={page} record={record} onSaved={saved} onReload={reload} />
              ) : (
                <Alert tone="warning">{t('verify.notWaiting')}</Alert>
              )}
            </div>
          </div>
        </>
      )}
    </QueryView>
  );
}

function Pictures({ path, prescription: p }: { path: string; prescription: Prescription }) {
  const { t } = useTranslation('prescriptions');
  const nameOf = useAttachmentName();
  const files = p.attachments.filter(isViewable);
  const [chosenId, setChosenId] = useState(files[0]?.attachmentId);
  const chosen = files.find((a) => a.attachmentId === chosenId) ?? files[0];
  return (
    <Section title={t('attachments.title')}>
      {!chosen && <Alert tone="warning">{t('verify.noPicture')}</Alert>}
      {p.attachments.some((a) => a.scanStatus === 'Pending') && <p className="my-2 text-sm text-muted">{t('attachments.scanHelp.Pending')}</p>}
      {chosen && (
        <div className="space-y-3">
          {files.length > 1 && (
            <SelectField label={t('attachments.file')} value={chosen.attachmentId} onChange={(e) => setChosenId(e.target.value)}>
              {files.map((a) => (
                <option key={a.attachmentId} value={a.attachmentId}>
                  {nameOf(a, p.attachments)}
                </option>
              ))}
            </SelectField>
          )}
          <AttachmentViewer key={chosen.attachmentId} path={path} attachment={chosen} number={p.number} />
          {chosen.scanStatus === 'NotScanned' && <p className="text-sm text-muted">{t('attachments.notScannedHelp')}</p>}
        </div>
      )}
    </Section>
  );
}

const CHECKLIST_VERSION = 1;

interface VerificationProps {
  path: string;
  page: string;
  record: Versioned<Prescription>;
  onSaved: (record: Versioned<Prescription>) => void;
  onReload: () => unknown;
}

function Verification({ path, page, record: { data: p, etag }, onSaved, onReload }: VerificationProps) {
  const { t } = useTranslation('prescriptions');
  const navigate = useNavigate();
  /** What was confirmed, for one version of the prescription: when somebody changes it, everything has to be read again. */
  const [confirmed, setConfirmed] = useState({ etag, names: [] as string[] });
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const alerts = useAlerts(path, p);

  const names = confirmed.etag === etag ? confirmed.names : [];
  const outdated = confirmed.etag !== etag && confirmed.names.length > 0;
  const checks = ['prescriberAndDateLegible', 'patientIdentityMatches', ...(p.attachments.some(isViewable) ? ['attachmentMatchesItems'] : [])];
  const missing = [...checks, ...p.items.map((i) => i.id)].filter((name) => !names.includes(name));
  const check = (name: string) => ({
    checked: names.includes(name),
    missing: tried && missing.includes(name),
    onChange: (checked: boolean) => setConfirmed({ etag, names: checked ? [...names, name] : names.filter((n) => n !== name) }),
  });

  /** The answer holds the changed item and the new ETag, so the prescription is not read (and logged) again. */
  const resolve = async (item: PrescriptionItem, medicineId: string) => {
    const resolved = await apiFetchWithEtag<PrescriptionItem>(`${path}/items/${item.id}/resolve`, { method: 'POST', body: { medicineId }, ifMatch: etag ?? undefined });
    setConfirmed({ etag: resolved.etag, names });
    onSaved({ data: { ...p, items: p.items.map((i) => (i.id === item.id ? resolved.data : i)) }, etag: resolved.etag });
  };

  const verify = async () => {
    setTried(true);
    setFailure(p.items.some((i) => !i.isResolved) ? 'PRESCRIPTIONS.ITEM_UNRESOLVED' : missing.length > 0 ? 'PRESCRIPTIONS.CHECKLIST_INCOMPLETE' : alerts.open.length > 0 ? 'PRESCRIPTIONS.ALERT_OVERRIDE_REQUIRED' : null);
    if (missing.length > 0 || alerts.open.length > 0) return;
    setBusy(true);
    try {
      const body = {
        checklistVersion: CHECKLIST_VERSION,
        checklist: { prescriberAndDateLegible: true, patientIdentityMatches: true, attachmentMatchesItems: p.attachments.some(isViewable) },
        itemAcknowledgements: p.items.map((i) => ({ itemId: i.id, verified: true })),
      };
      onSaved(await apiFetchWithEtag<Prescription>(`${path}/verify`, { method: 'POST', body, ifMatch: etag ?? undefined }));
      await navigate(page, { state: { message: 'verified' } });
    } catch (error) {
      setFailure(error);
      setBusy(false);
      if (hasCode(error, 'PRESCRIPTIONS.ALERT_OVERRIDE_REQUIRED')) void alerts.query.refetch(); // recorded after the page was opened
    }
  };

  return (
    <>
      <AlertsSection prescription={p} alerts={alerts} />
      <Section title={t('items')}>
        <ul className="space-y-4">
          {p.items.map((i) => (
            <VerifyItem key={i.id} item={i} {...check(i.id)} onResolve={(medicineId) => resolve(i, medicineId)} onReload={onReload} />
          ))}
        </ul>
      </Section>
      <Section title={t('verify.checklist')}>
        <div className="space-y-3 rounded-md border border-line bg-surface p-4">
          {checks.map((name) => (
            <Check key={name} label={t(`verify.checks.${name === 'patientIdentityMatches' && !p.patientId ? 'noPatient' : name}`)} {...check(name)} />
          ))}
        </div>
      </Section>
      <div className="space-y-4">
        {outdated && <Alert tone="warning">{t('verify.changedMeanwhile')}</Alert>}
        <ErrorAlert error={failure} onReload={onReload} />
        <Button busy={busy} onClick={() => void verify()}>
          {t('verify.confirm')}
        </Button>
      </div>
    </>
  );
}
