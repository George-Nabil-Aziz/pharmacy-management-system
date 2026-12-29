import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetchWithEtag } from '../../api/client';
import { useCan } from '../../auth/session';
import { useOrganizationSetting } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Section } from '../../ui/Section';
import { Attachments } from './Attachments';
import { DispensingRecords } from './DispensingRecords';
import { HeaderDialog } from './EditDialogs';
import { History } from './History';
import { Items } from './Items';
import { PrescriptionFacts } from './PrescriptionFacts';
import { CANCEL_REASON, canCancel, canDispense, canEdit, canRefill, prescriptionKey, prescriptionsPage, prescriptionsPath, type Prescription } from './prescriptions';
import { PrescriptionStatus } from './PrescriptionStatus';
import { useScanProgress } from './useScanProgress';

/** One prescription with its items, pictures and history (US-08-03…11). */
export function PrescriptionPage() {
  const { branchId, prescriptionId } = useParams() as { branchId: string; prescriptionId: string };
  const path = `${prescriptionsPath(branchId)}/${prescriptionId}`;
  const { query, version, reload, refresh, saved } = useRecord<Prescription>(prescriptionKey(branchId, prescriptionId), path);
  useScanProgress(path, query.data?.data, refresh);
  return (
    <QueryView query={query}>
      {(record) => <PrescriptionView key={prescriptionId} path={path} record={record} version={version} onSaved={saved} onReload={reload} onChanged={refresh} />}
    </QueryView>
  );
}

interface Props {
  path: string;
  record: Versioned<Prescription>;
  version: number;
  onSaved: (record: Versioned<Prescription>) => void;
  onReload: () => unknown;
  /** After a change whose answer is not the whole prescription. */
  onChanged: () => Promise<unknown>;
}

function PrescriptionView({ path, record, version, onSaved, onReload, onChanged }: Props) {
  const { t } = useTranslation('prescriptions');
  const p = record.data;
  const [canCreate, canVerify, mayCancel] = [useCan('prescriptions.prescriptions.create'), useCan('prescriptions.prescriptions.verify'), useCan('prescriptions.prescriptions.cancel')];
  const [maySell, mayUse] = [useCan('sales.pos.sell'), useCan('prescriptions.dispense')];
  const mayDispense = maySell && mayUse;
  const refills = useOrganizationSetting('AllowPrescriptionRefills', false);
  const [open, setOpen] = useState<'edit' | 'submit' | 'refill' | 'cancel' | null>(null);
  const [message, setMessage] = useState(useHistoryMessage());
  const editable = canCreate && canEdit(p.status);
  const save = (next: Versioned<Prescription>, done: string) => {
    onSaved(next);
    setOpen(null);
    setMessage(done);
  };
  const act = async (action: 'submit' | 'refills' | 'cancel', done: string, body?: unknown) => save(await apiFetchWithEtag<Prescription>(`${path}/${action}`, { method: 'POST', body, ifMatch: record.etag ?? undefined }), done);
  const dialog = { onReload, onClose: () => setOpen(null) };
  return (
    <>
      <PageHeader title={p.number} description={<PrescriptionStatus status={p.status} />}>
        {canCreate && p.status === 'Draft' && <Button onClick={() => setOpen('submit')}>{t('submit')}</Button>}
        {canVerify && p.status === 'PendingVerification' && <ButtonLink to={`${prescriptionsPage(p.branchId)}/${p.id}/verify`}>{t('verify.open')}</ButtonLink>}
        {mayDispense && canDispense(p.status) && <ButtonLink to={`/b/${p.branchId}/pos?prescription=${p.id}`}>{t('dispensing.open')}</ButtonLink>}
        {refills && canVerify && canRefill(p) && <Button onClick={() => setOpen('refill')}>{t('refills.start')}</Button>}
        {mayCancel && canCancel(p.status) && (
          <Button variant="danger" onClick={() => setOpen('cancel')}>
            {t('cancelPrescription')}
          </Button>
        )}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        {message && <Alert>{t(`messages.${message}`)}</Alert>}
        {p.status === 'PendingVerification' && !canVerify && <Alert>{t('waitsForPharmacist')}</Alert>}
      </div>
      <Section
        title={t('details')}
        actions={
          editable && (
            <Button variant="secondary" onClick={() => setOpen('edit')}>
              {t('edit')}
            </Button>
          )
        }
      >
        <PrescriptionFacts prescription={p} />
      </Section>
      <Items path={path} record={record} version={version} editable={editable} onChanged={onChanged} onReload={onReload} />
      <DispensingRecords prescription={p} />
      <Attachments path={path} prescription={p} onChanged={onChanged} />
      <History changes={p.history} />
      {open === 'edit' && <HeaderDialog key={version} path={path} record={record} onSaved={(next) => save(next, 'saved')} {...dialog} />}
      {open === 'submit' && (
        <ConfirmDialog title={t('submit')} confirmLabel={t('submit')} onConfirm={() => act('submit', 'submitted')} {...dialog}>
          <p>{t('submitHelp')}</p>
          {p.attachments.length === 0 && <p>{t('submitWithoutPicture')}</p>}
        </ConfirmDialog>
      )}
      {open === 'refill' && (
        <ConfirmDialog title={t('refills.start')} confirmLabel={t('refills.start')} onConfirm={() => act('refills', 'refilled')} {...dialog}>
          <p>{t('refills.help')}</p>
        </ConfirmDialog>
      )}
      {open === 'cancel' && (
        <ReasonDialog title={t('cancelPrescription')} rule={CANCEL_REASON} danger onSubmit={(reason) => act('cancel', 'cancelled', { reason })} onClose={dialog.onClose}>
          <p>{t('cancelHelp')}</p>
        </ReasonDialog>
      )}
    </>
  );
}
