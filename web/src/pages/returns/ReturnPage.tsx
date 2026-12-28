import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { loadTexts } from '../../i18n';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printPage } from '../../lib/print';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { FormDialog } from '../../ui/FormDialog';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import { cashKey, cashPage, useOwnSession } from '../cash/cash';
import { showExpiry } from '../receipts/receipts';
import { salesKey, salesPage } from '../sales/sales';
import { InspectButtons, InspectDialog, type Inspection } from './InspectDialog';
import { RefundFields } from './RefundFields';
import { ReturnPaper } from './ReturnPaper';
import { refundsOf, returnsKey, returnsPath, suggestedInput, type RefundableCard, type RefundInput, type ReturnReceipt, type SalesReturn } from './returns';
import { DispositionBadge, ReturnStatus } from './ReturnStatus';

/** One return with its approval, refund, inspection and receipt. */
export function ReturnPage() {
  const { branchId, returnId } = useParams() as { branchId: string; returnId: string };
  const found = useQuery({ queryKey: [...returnsKey(branchId), 'detail', returnId], queryFn: () => apiFetch<SalesReturn>(`${returnsPath(branchId)}/${returnId}`), staleTime: 0 });
  return <QueryView query={found}>{(data) => <ReturnView key={returnId} branchId={branchId} data={data} />}</QueryView>;
}

function ReturnView({ branchId, data: r }: { branchId: string; data: SalesReturn }) {
  const { t } = useTranslation(['returns', 'sales']);
  const format = useFormatSettings();
  const nameOf = useMedicineNames();
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  const [canApprove, canInspect, userId] = [useCan('sales.returns.approve'), useCan('sales.returns.inspect'), useSession((s) => s.me!.userId)];
  const [open, setOpen] = useState<'approve' | 'reject' | Inspection | null>(null);
  const [message, setMessage] = useState(useHistoryMessage());
  const printing = useReturnPrinting(branchId, r.id);
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  const decide = canApprove && r.status === 'PendingApproval' && r.createdByUserId !== userId;

  const act = async (action: 'approve' | 'reject', body: unknown) => {
    try {
      await apiFetch(`${returnsPath(branchId)}/${r.id}/${action}`, { method: 'POST', body, idempotencyKey: keyFor([action, body]) });
    } finally {
      await Promise.all([returnsKey(branchId), salesKey(branchId), cashKey(branchId)].map((queryKey) => queries.invalidateQueries({ queryKey }))); // also when somebody else was faster
    }
    setOpen(null);
    setMessage(action === 'approve' ? 'completed' : 'rejected');
  };
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={r.returnNumber ?? t('noNumber')} description={<ReturnStatus status={r.status} />}>
          {decide && (
            <>
              <Button onClick={() => setOpen('approve')}>{t('approve')}</Button>
              <Button variant="danger" onClick={() => setOpen('reject')}>
                {t('reject')}
              </Button>
            </>
          )}
          {r.status === 'Completed' && (
            <Button variant="secondary" busy={printing.busy} onClick={() => void printing.print()}>
              {t(r.prints.length > 0 ? 'reprint' : 'print')}
            </Button>
          )}
        </PageHeader>
        <div className="mb-4 space-y-3 empty:hidden">
          {message && <Alert>{t(`messages.${message}`)}</Alert>}
          <ErrorAlert error={printing.failure} />
        </div>
        <div className="mb-8">
          <Facts
            items={[
              {
                label: t('invoice'),
                value: (
                  <Link to={`${salesPage(branchId)}/${r.saleId}`} className="text-accent underline">
                    <bdi dir="ltr">{r.invoiceNumber}</bdi>
                  </Link>
                ),
              },
              { label: t('createdAt'), value: <bdi>{formatDateTime(r.createdAt, format)}</bdi> },
              { label: t('createdBy'), value: <bdi>{r.createdByName}</bdi> },
              { label: t('reason'), value: <bdi>{r.reason}</bdi> },
              { label: t('refundTotal'), value: <strong>{money(r.refundTotal)}</strong> },
              ...(r.otherReturnsTotal ? [{ label: t('otherReturns'), value: money(r.otherReturnsTotal) }] : []),
              ...(r.overrideReason ? [{ label: t('overrideReason'), value: <bdi>{r.overrideReason}</bdi> }] : []),
              ...(r.rejection ? [{ label: t('rejectionReason'), value: <bdi>{r.rejection.reason}</bdi> }] : []),
            ]}
          />
        </div>
        <Section title={t('lines')}>
          <DataTable
            caption={t('lines')}
            rows={r.lines}
            empty=""
            columns={[
              { header: t('medicine'), cell: (l) => <MedicineName medicine={{ tradeNameEn: l.medicineNameEn, tradeNameAr: l.medicineNameAr }} /> },
              {
                header: t('batch'),
                cell: (l) => (
                  <>
                    <bdi dir="ltr">{l.batchNumber}</bdi> · <bdi dir="ltr">{showExpiry(l.expiryDate)}</bdi>
                  </>
                ),
              },
              {
                header: t('quantity'),
                cell: (l) => (
                  <>
                    <bdi>{formatNumber(l.quantityBaseUnits, format)}</bdi> <bdi>{localName({ nameEn: l.baseUnitNameEn, nameAr: l.baseUnitNameAr }, format.language)}</bdi>
                  </>
                ),
              },
              { header: t('refundOf'), numeric: true, cell: (l) => money(l.refundAmount) },
              {
                header: t('inspected'),
                cell: (l) => (
                  <>
                    <DispositionBadge disposition={l.disposition} />
                    {l.dispositionNote && (
                      <p className="text-sm">
                        <bdi>{l.dispositionNote}</bdi>
                      </p>
                    )}
                    {canInspect && r.status === 'Completed' && l.disposition === 'PendingInspection' && <InspectButtons returnId={r.id} lineId={l.id} name={nameOf({ tradeNameEn: l.medicineNameEn, tradeNameAr: l.medicineNameAr }).primary} onOpen={setOpen} />}
                  </>
                ),
              },
            ]}
          />
        </Section>
        {r.status === 'Completed' && (
          <Section title={t('refunds')}>
            <DataTable
              caption={t('refunds')}
              rows={r.refunds}
              empty={t('noRefunds')}
              columns={[
                { header: t('refundedWith'), cell: (f) => t(`sales:methods.${f.method}`) },
                { header: t('amount'), numeric: true, cell: (f) => money(f.amount) },
                { header: t('sales:reference'), cell: (f) => <bdi dir="ltr">{f.terminalReference}</bdi> },
              ]}
            />
          </Section>
        )}
      </div>
      {open === 'approve' && <ApproveDialog branchId={branchId} total={Math.round(r.refundTotal * 100)} cards={r.refundableCards ?? []} suggested={suggestedInput(r.suggestedRefunds ?? [{ method: 'Cash', amount: r.refundTotal, cardLast4: null }])} onClose={() => setOpen(null)} onApprove={(body) => act('approve', body)} />}
      {open === 'reject' && <ReasonDialog title={t('reject')} rule={{ min: 10, max: 250, code: 'SALES.REASON_REQUIRED' }} danger onSubmit={(reason) => act('reject', { reason })} onClose={() => setOpen(null)} />}
      {open !== null && typeof open === 'object' && <InspectDialog key={`${open.lineId}${open.disposition}`} branchId={branchId} inspection={open} onClose={() => setOpen(null)} />}
      {printing.paper}
    </>
  );
}

/** The approver gives the money back as it was paid, the cash out of their own drawer (US-06-22-AC3, FR-06-050). */
function ApproveDialog({ branchId, total, cards, suggested, onApprove, onClose }: { branchId: string; total: number; cards: RefundableCard[]; suggested: RefundInput; onApprove: (body: unknown) => Promise<void>; onClose: () => void }) {
  const { t } = useTranslation('returns');
  const format = useFormatSettings();
  const session = useOwnSession(branchId);
  const [refund, setRefund] = useState(suggested);
  const [checked, setChecked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const refunds = refundsOf(total, refund, cards);
  return (
    <FormDialog
      title={t('approve')}
      submitLabel={t('approve')}
      busy={busy}
      failure={failure}
      onClose={onClose}
      onSubmit={async (e) => {
        e.preventDefault();
        setChecked(true);
        if (!session.data || refunds === null) return;
        setBusy(true);
        setFailure(null);
        try {
          await onApprove({ cashSessionId: session.data.id, refunds });
        } catch (error) {
          setFailure(error);
          setBusy(false);
        }
      }}
    >
      <p>{t('approveHelp', { amount: formatMoney(total / 100, format) })}</p>
      <ErrorAlert error={session.error} />
      {session.data === null ? (
        <Alert tone="warning">
          <p>{t('noSession')}</p>
          <p className="mt-3 text-ink">
                <ButtonLink to={cashPage(branchId)} variant="secondary">
                  {t('openSession')}
                </ButtonLink>
              </p>
        </Alert>
      ) : (
        <RefundFields total={total} cards={cards} value={refund} checked={checked} onChange={setRefund} />
      )}
    </FormDialog>
  );
}

/** Like useInvoicePrinting: every print is numbered by the server, and trying again after a failure is the same print. */
function useReturnPrinting(branchId: string, returnId: string) {
  const queries = useQueryClient();
  const [receipt, setReceipt] = useState<ReturnReceipt | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const key = useRef<string | null>(null);
  const print = async () => {
    key.current ??= crypto.randomUUID();
    setBusy(true);
    setFailure(null);
    try {
      const printed = await apiFetch<ReturnReceipt>(`${returnsPath(branchId)}/${returnId}/prints`, { method: 'POST', body: {}, idempotencyKey: key.current });
      key.current = null;
      await loadTexts(printed.language, 'invoice');
      setReceipt(printed);
      await queries.invalidateQueries({ queryKey: [...returnsKey(branchId), 'detail', returnId] });
    } catch (error) {
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };
  useEffect(() => {
    if (receipt) printPage(receipt.format);
  }, [receipt]);
  return { print, busy, failure, paper: receipt && <ReturnPaper receipt={receipt} /> };
}
