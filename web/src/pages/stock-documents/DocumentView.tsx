import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, hasCode } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable, Pagination } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import { useUserNames } from '../users/users';
import { DiscardButton } from './DiscardButton';
import { batchName, documentsPath, KINDS, REASON, useBatch, type DocumentLine, type Kind, type StockDocument } from './documents';
import { DocumentValue } from './DocumentsPage';
import { DocumentStatus } from './DocumentStatus';
import { Shortages } from './Shortages';

const LINES_SHOWN = 100;

interface Props {
  kind: Kind;
  branchId: string;
  record: Versioned<StockDocument>;
  /** Reads the document again, with a message about what was done. */
  onChanged: (message?: string) => Promise<unknown>;
}

/** A document that is not edited any more, with the decision about one that waits for it (US-04-12). */
export function DocumentView({ kind, branchId, record: { data: d, etag }, onChanged }: Props) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const userName = useUserNames();
  const names = useMedicineNames();
  const userId = useSession((s) => s.me!.userId);
  const canCreate = useCan(KINDS[kind].create);
  const mayApprove = useCan(KINDS[kind].approve ?? '');
  const keyFor = useIdempotencyKey();
  const [deciding, setDeciding] = useState<'approve' | 'reject' | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const path = `${documentsPath(branchId, kind)}/${d.id}`;
  const lines = d.lines ?? [];
  const waits = d.status === 'PendingApproval' && mayApprove;
  // BR-G-28: whoever wrote any of it needs somebody else to decide.
  const isOwn = [d.createdBy, d.submittedBy, ...(d.editedBy ?? [])].includes(userId);
  const moment = (at: string, by: string | null) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi> {by && userName && <span className="block"><bdi>{userName(by)}</bdi></span>}
    </>
  );
  const batchOf = (id: string) => {
    const line = lines.find((l) => l.batchId === id);
    return line ? `${names(line.medicine).primary} · ${batchName(line)}` : '';
  };
  const close = () => {
    setDeciding(null);
    setFailure(null);
  };
  /** Keeps the refusal to show its details, and lets the dialog show its text. */
  const decide = async (request: () => Promise<unknown>, message: string) => {
    setFailure(null);
    try {
      await request();
    } catch (error) {
      setFailure(error);
      throw error;
    }
    await onChanged(message);
    close();
  };
  const details = (
    <>
      <Shortages error={failure} nameOf={batchOf} />
      {hasCode(failure, 'INVENTORY.INVALID_STATE_TRANSITION') && (
        <Button variant="secondary" onClick={() => void onChanged().then(close)}>
          {t('common:reload')}
        </Button>
      )}
    </>
  );
  return (
    <>
      <PageHeader title={d.number ?? t('draftOf', { date: formatDateTime(d.createdAt, format) })} description={<DocumentStatus status={d.status} />}>
        {/* A draft is shown here when the opening balances were closed. */}
        {d.status === 'Draft' && canCreate && <DiscardButton kind={kind} branchId={branchId} id={d.id} etag={() => etag ?? undefined} onReload={onChanged} />}
        {waits && !isOwn && (
          <>
            <Button variant="danger" onClick={() => setDeciding('reject')}>
              {t('reject.open')}
            </Button>
            <Button onClick={() => setDeciding('approve')}>{t('approve.open')}</Button>
          </>
        )}
      </PageHeader>
      <div className="space-y-6">
        {d.status === 'PendingApproval' && <Alert tone="warning">{t(waits && isOwn ? 'ownDocument' : 'waiting')}</Alert>}
        <Facts
          items={[
            { label: t('document'), value: kind === 'writeOffs' ? t(`types.${d.writeOffType}`) : t(`${kind}.document`) },
            { label: t('createdAt'), value: moment(d.createdAt, d.createdBy) },
            ...(d.submittedAt ? [{ label: t(kind === 'openingBalances' ? 'postedAt' : 'submittedAt'), value: moment(d.submittedAt, d.submittedBy) }] : []),
            ...(d.approvedAt ? [{ label: t('approvedAt'), value: moment(d.approvedAt, d.approvedBy) }] : []),
            ...(d.rejectedAt
              ? [
                  { label: t('rejectedAt'), value: moment(d.rejectedAt, d.rejectedBy) },
                  { label: t('reject.reason'), value: <bdi>{d.rejectionReason}</bdi> },
                ]
              : []),
            ...(d.value === undefined ? [] : [{ label: t('value'), value: <DocumentValue document={d} /> }]),
            ...(d.note ? [{ label: t('note'), value: <bdi className="whitespace-pre-line">{d.note}</bdi> }] : []),
          ]}
        />
        <Lines kind={kind} branchId={branchId} lines={lines} />
      </div>
      {deciding === 'approve' && (
        <ConfirmDialog
          title={t('approve.open')}
          confirmLabel={t('approve.confirm')}
          onClose={close}
          onConfirm={() => decide(() => apiFetch(`${path}/approve`, { method: 'POST', idempotencyKey: keyFor({ id: d.id, etag }) }), 'approved')}
        >
          <p>{t('approve.help')}</p>
          {details}
        </ConfirmDialog>
      )}
      {deciding === 'reject' && (
        <ReasonDialog title={t('reject.open')} rule={REASON} danger onClose={close} onSubmit={(reason) => decide(() => apiFetch(`${path}/reject`, { method: 'POST', body: { reason }, ifMatch: etag ?? undefined }), 'rejected')}>
          <p>{t('reject.help')}</p>
          {details}
        </ReasonDialog>
      )}
    </>
  );
}

function Lines({ kind, branchId, lines }: { kind: Kind; branchId: string; lines: DocumentLine[] }) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const [page, setPage] = useState(1);
  const has = (part: (l: DocumentLine) => unknown) => lines.some((l) => part(l) !== null && part(l) !== undefined);
  return (
    <Section title={t('lines')}>
      <DataTable
        caption={t('lines')}
        rows={lines.slice((page - 1) * LINES_SHOWN, page * LINES_SHOWN)}
        empty={t('noLines')}
        columns={[
          {
            header: t('medicine'),
            cell: (l) => (
              <>
                <MedicineName medicine={l.medicine} />{' '}
                <bdi dir="ltr" className="text-sm">
                  {l.medicine.strengthText}
                </bdi>
              </>
            ),
          },
          { header: t('line.batch'), cell: (l) => (l.direction === 'Reclassify' ? <Reclassified branchId={branchId} line={l} /> : <bdi dir="ltr" className="whitespace-nowrap">{batchName(l)}</bdi>) },
          ...(kind === 'adjustments'
            ? [
                { header: t('line.action'), cell: (l: DocumentLine) => t(`actions.${l.direction}`) },
                { header: t('common:reason'), cell: (l: DocumentLine) => t(`reasons.${l.reasonCode}`) },
              ]
            : []),
          { header: t('line.units'), numeric: true, cell: (l) => formatNumber(l.quantity, format) },
          ...(has((l) => l.unitCost) ? [{ header: t('line.cost'), numeric: true, cell: (l: DocumentLine) => l.unitCost !== undefined && <bdi>{formatMoney(l.unitCost, format, 4)}</bdi> }] : []),
          ...(has((l) => l.sellingPriceOverride) ? [{ header: t('line.price'), numeric: true, cell: (l: DocumentLine) => l.sellingPriceOverride !== null && <bdi>{formatMoney(l.sellingPriceOverride, format, 4)}</bdi> }] : []),
          ...(has((l) => l.note) ? [{ header: t('line.note'), cell: (l: DocumentLine) => <bdi className="block min-w-40">{l.note}</bdi> }] : []),
        ]}
      />
      <Pagination page={{ items: [], page, pageSize: LINES_SHOWN, totalCount: lines.length }} onPage={setPage} />
    </Section>
  );
}

/** The wrong label and the right one. The document names only the right one, so the other is read when the user may see batches. */
function Reclassified({ branchId, line }: { branchId: string; line: DocumentLine }) {
  const { t } = useTranslation('stockDocuments');
  const source = useBatch(branchId, line.batchId, useCan('inventory.batches.read'));
  return (
    <span className="block min-w-40">
      {source && (
        <span className="block">
          {t('line.from')} <bdi dir="ltr">{batchName(source)}</bdi>
        </span>
      )}
      {t('line.to')} <bdi dir="ltr">{batchName(line)}</bdi>
    </span>
  );
}
