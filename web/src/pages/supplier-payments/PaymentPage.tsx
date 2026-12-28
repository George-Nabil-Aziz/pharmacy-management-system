import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, hasCode } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printPage } from '../../lib/print';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts } from '../../ui/Section';
import { REASON, SUPPLIERS } from '../suppliers/suppliers';
import { AllocateDialog } from './AllocateDialog';
import { invoicePage, paymentsKey, paymentsPath, type Payment } from './payments';
import { PaymentStatus } from './PaymentStatus';

/** One payment to a supplier, which is also the printed voucher (US-05-18, US-05-19). */
export function PaymentPage() {
  const { branchId, paymentId } = useParams() as { branchId: string; paymentId: string };
  const query = useQuery({ queryKey: [...paymentsKey(branchId), 'detail', paymentId], queryFn: () => apiFetch<Payment>(`${paymentsPath(branchId)}/${paymentId}`), staleTime: 0 });
  return <QueryView query={query}>{(payment) => <PaymentView key={paymentId} branchId={branchId} payment={payment} onReload={query.refetch} />}</QueryView>;
}

function PaymentView({ branchId, payment: p, onReload }: { branchId: string; payment: Payment; onReload: () => unknown }) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const canPay = useCan('procurement.supplier-payments.create');
  const canReverse = useCan('procurement.supplier-payments.reverse');
  const seesInvoices = useCan('procurement.supplier-invoices.read');
  const branch = useSession((s) => s.me!.branches.find((b) => b.id === branchId));
  const supplierPath = useEntityPath()({ type: 'Supplier', id: p.supplier.id });
  const keyFor = useIdempotencyKey();
  const [message, setMessage] = useState(useHistoryMessage());
  const [open, setOpen] = useState<'allocate' | 'reverse' | null>(null);
  const [outdated, setOutdated] = useState(false);
  const recorded = p.status === 'Recorded';
  const supplier = <bdi>{localName(p.supplier, format.language)}</bdi>;
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  const moment = (at: string, by: string | null) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi>
      <span className="block">
        <bdi>{by}</bdi>
      </span>
    </>
  );
  const changed = (payment: Payment, done: string) => {
    queries.setQueryData([...paymentsKey(branchId), 'detail', p.id], payment);
    void queries.invalidateQueries({ queryKey: [...paymentsKey(branchId), 'list'] });
    void queries.invalidateQueries({ queryKey: [...SUPPLIERS, 'ledger'] });
    setOpen(null);
    setMessage(done);
  };
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={p.number} description={<PaymentStatus status={p.status} />}>
          <Button variant="secondary" onClick={() => printPage('A4')}>
            {t('print')}
          </Button>
          {canPay && p.unallocatedAmount > 0 && <Button onClick={() => setOpen('allocate')}>{t('allocate')}</Button>}
          {canReverse && recorded && (
            <Button variant="danger" onClick={() => setOpen('reverse')}>
              {t('reverse')}
            </Button>
          )}
        </PageHeader>
        <div className="mb-4 empty:hidden">{message && <Alert>{t(`messages.${message}`)}</Alert>}</div>
      </div>
      <article aria-label={p.number} className="print-area space-y-4">
        <header className="hidden print:block">
          <p className="font-semibold">
            <bdi>{branch?.name}</bdi>
          </p>
          <h2 className="text-lg font-semibold">
            {t('voucher')} <bdi dir="ltr">{p.number}</bdi> {!recorded && <>({t('statuses.Reversed')})</>}
          </h2>
        </header>
        <Facts
          items={[
            {
              label: t('paidTo'),
              value: supplierPath ? (
                <Link to={`${supplierPath}?branch=${branchId}`} className="text-accent underline print:text-inherit print:no-underline">
                  {supplier}
                </Link>
              ) : (
                supplier
              ),
            },
            { label: t('amount'), value: <strong>{money(p.amount)}</strong> },
            { label: t('paymentDate'), value: <bdi>{formatDate(p.paymentDate, format)}</bdi> },
            { label: t('method'), value: t(`methods.${p.method}`) },
            ...(p.bankReference ? [{ label: t('bankReference'), value: <bdi dir="ltr">{p.bankReference}</bdi> }] : []),
            ...(p.chequeNumber
              ? [
                  { label: t('chequeNumber'), value: <bdi dir="ltr">{p.chequeNumber}</bdi> },
                  { label: t('chequeBankName'), value: <bdi>{p.chequeBankName}</bdi> },
                  { label: t('chequeDueDate'), value: <bdi>{formatDate(p.chequeDueDate!, format)}</bdi> },
                ]
              : []),
            ...(recorded
              ? [
                  { label: t('allocated'), value: money(p.allocatedAmount) },
                  { label: t('unallocated'), value: money(p.unallocatedAmount) },
                ]
              : []),
            { label: t('recordedAt'), value: moment(p.recordedAt, p.recordedByName) },
            ...(p.reversedAt
              ? [
                  { label: t('reversedAt'), value: moment(p.reversedAt, p.reversedByName) },
                  { label: t('reversalReason'), value: <bdi>{p.reversalReason}</bdi> },
                ]
              : []),
            ...(p.notes ? [{ label: t('notes'), value: <bdi className="whitespace-pre-line">{p.notes}</bdi> }] : []),
          ]}
        />
        {p.method === 'Cash' && recorded && <p className="text-sm text-muted print:hidden">{t('cashHint')}</p>}
        <h2 className="text-lg font-semibold">{t('paidInvoices')}</h2>
        <DataTable
          caption={t('paidInvoices')}
          rows={p.allocations}
          empty={t('noAllocations')}
          columns={[
            {
              header: t('invoice'),
              cell: (a) => (
                <>
                  <bdi dir="ltr">{a.supplierInvoiceNumber}</bdi>
                  <span className="block text-sm whitespace-nowrap">
                    {seesInvoices ? (
                      <Link to={invoicePage(branchId, a.supplierInvoiceId)} className="text-accent underline print:text-inherit print:no-underline">
                        <bdi dir="ltr">{a.invoiceNumber}</bdi>
                      </Link>
                    ) : (
                      <bdi dir="ltr">{a.invoiceNumber}</bdi>
                    )}
                  </span>
                </>
              ),
            },
            { header: t('dueDate'), cell: (a) => <bdi>{formatDate(a.dueDate, format)}</bdi> },
            {
              header: t('amount'),
              numeric: true,
              cell: (a) => (
                <>
                  {money(Math.abs(a.amount))} {a.amount < 0 && <span className="block text-sm text-danger">{t('takenBack')}</span>}
                </>
              ),
            },
          ]}
        />
        <div className="hidden grid-cols-2 gap-8 pt-12 print:grid">
          <p className="border-t border-current pt-1">{t('signaturePaid')}</p>
          <p className="border-t border-current pt-1">{t('signatureReceived')}</p>
        </div>
      </article>
      {open === 'allocate' && <AllocateDialog branchId={branchId} payment={p} onClose={() => setOpen(null)} onAllocated={(payment) => changed(payment, 'allocated')} />}
      {open === 'reverse' && (
        <ReasonDialog
          title={t('reverse')}
          rule={REASON}
          danger
          onClose={() => setOpen(null)}
          onSubmit={async (reason) => {
            try {
              changed(await apiFetch<Payment>(`${paymentsPath(branchId)}/${p.id}/reverse`, { method: 'POST', body: { reason }, idempotencyKey: keyFor({ id: p.id, reason }) }), 'reversed');
            } catch (error) {
              setOutdated(hasCode(error, 'PROCUREMENT.PAYMENT_ALREADY_REVERSED'));
              throw error;
            }
          }}
        >
          <p>{t('reverseHelp', { amount: formatMoney(p.amount, format) })}</p>
          {outdated && (
            <Button
              variant="secondary"
              onClick={() => {
                setOpen(null);
                void onReload();
              }}
            >
              {t('common:reload')}
            </Button>
          )}
        </ReasonDialog>
      )}
    </>
  );
}
