import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printPage } from '../../lib/print';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable, type Page } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { receiptsKey, receiptsPage, receiptsPath, type ReceiptListItem } from '../receipts/receipts';
import { ReceiptStatus } from '../receipts/ReceiptStatus';
import { useUserNames } from '../users/users';
import { ordersPath, type Order, type OrderLine } from './orders';
import { OrderStatus } from './OrderStatus';
import { StepDialog } from './StepDialog';

export type Step = 'submit' | 'approve' | 'reject' | 'cancel' | 'close';

interface Props {
  branchId: string;
  record: Versioned<Order>;
  /** What was just done on this page. */
  done: Step | null;
  onChanged: (step: Step) => (record: Versioned<Order>) => void;
  onReload: () => Promise<unknown>;
}

/** A purchase order that is not edited any more, with the steps that are possible now (US-05-10, US-05-11, US-05-12); also what is printed. */
export function OrderView({ branchId, record: { data: o, etag }, done, onChanged, onReload }: Props) {
  const { t } = useTranslation('purchaseOrders');
  const format = useFormatSettings();
  const userId = useSession((s) => s.me!.userId);
  const branch = useSession((s) => s.me!.branches.find((b) => b.id === branchId));
  const mayApprove = useCan('procurement.purchase-orders.approve');
  const mayCancel = useCan('procurement.purchase-orders.cancel');
  const mayReceive = useCan('procurement.receipts.create');
  const seesReceipts = useCan('procurement.receipts.read');
  const supplierPath = useEntityPath()({ type: 'Supplier', id: o.supplier.id });
  const userName = useUserNames();
  const [step, setStep] = useState<Exclude<Step, 'submit'> | null>(null);
  const waits = o.status === 'Submitted';
  const isOpen = o.status === 'Approved' || o.status === 'PartiallyReceived';
  const hasReceipts = o.status === 'PartiallyReceived' || o.status === 'Received';
  const isOwn = [o.createdBy, o.submittedBy, ...o.editedBy].includes(userId); // the server refuses their approval
  const supplier = <bdi>{localName(o.supplier, format.language)}</bdi>;
  const moment = (at: string, by: string | null) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi> {by && userName && <span className="block"><bdi>{userName(by)}</bdi></span>}
    </>
  );
  const ended = (name: 'cancelled' | 'closed', at: string | null, by: string | null, reason: string | null) =>
    at ? [{ label: t(`${name}At`), value: moment(at, by) }, ...(reason ? [{ label: t(`${name}Reason`), value: <bdi>{reason}</bdi> }] : [])] : [];
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={o.number} description={<OrderStatus status={o.status} />}>
          <Button variant="secondary" onClick={() => printPage('A4')}>
            {t('print')}
          </Button>
          {(waits || o.status === 'Approved' || o.status === 'Draft') && mayCancel && (
            <Button variant="danger" onClick={() => setStep('cancel')}>
              {t('steps.cancel.open')}
            </Button>
          )}
          {hasReceipts && mayApprove && (
            <Button variant="secondary" onClick={() => setStep('close')}>
              {t('steps.close.open')}
            </Button>
          )}
          {waits && mayApprove && (
            <Button variant="secondary" onClick={() => setStep('reject')}>
              {t('steps.reject.open')}
            </Button>
          )}
          {waits && mayApprove && !isOwn && <Button onClick={() => setStep('approve')}>{t('steps.approve.open')}</Button>}
          {isOpen && mayReceive && seesReceipts && <ButtonLink to={`${receiptsPage(branchId)}/new?order=${o.id}`}>{t('receive')}</ButtonLink>}
        </PageHeader>
        <div className="mb-4 space-y-3 empty:hidden">
          {done && <Alert>{t(`done.${done === 'submit' && !waits ? 'submitApproved' : done}`)}</Alert>}
          {waits && <Alert tone="warning">{t(mayApprove && isOwn ? 'ownOrder' : 'waiting')}</Alert>}
          {waits && o.creditLimitAcknowledgedBy && <Alert tone="warning">{t('exceedsCredit')}</Alert>}
          {(waits || isOpen) && o.supplier.status === 'Inactive' && <Alert tone="warning">{t('supplierInactive')}</Alert>}
        </div>
      </div>
      <article aria-label={o.number} className="print-area space-y-4">
        <header className="hidden print:block">
          <p className="font-semibold">
            <bdi>{branch?.name}</bdi>
          </p>
          <h2 className="text-lg font-semibold">
            {t('order')} <bdi dir="ltr">{o.number}</bdi> {!(isOpen || hasReceipts) && <>({t(`statuses.${o.status}`)})</>}
          </h2>
        </header>
        <Facts
          items={[
            {
              label: t('supplier'),
              value: supplierPath ? (
                <Link to={supplierPath} className="text-accent underline print:text-inherit print:no-underline">
                  {supplier}
                </Link>
              ) : (
                supplier
              ),
            },
            { label: t('expectedDate'), value: o.expectedDeliveryDate ? <bdi>{formatDate(o.expectedDeliveryDate, format)}</bdi> : t('noDate') },
            { label: t('createdAt'), value: moment(o.createdAt, o.createdBy) },
            ...(o.submittedAt ? [{ label: t('submittedAt'), value: moment(o.submittedAt, o.submittedBy) }] : []),
            ...(o.approvedAt ? [{ label: t('approvedAt'), value: <>{moment(o.approvedAt, o.approvedBy)}{o.approvalMode === 'BelowThreshold' && <span className="block text-sm text-muted">{t('belowThreshold')}</span>}</> }] : []),
            ...(o.status === 'Draft' && o.rejectionReason ? [{ label: t('sentBack'), value: <bdi>{o.rejectionReason}</bdi> }] : []),
            ...ended('cancelled', o.cancelledAt, o.cancelledBy, o.cancellationReason),
            ...ended('closed', o.closedAt, o.closedBy, o.closeReason),
            { label: t('total'), value: <bdi className="font-semibold">{formatMoney(o.totalAmount, format)}</bdi> },
            ...(o.notes ? [{ label: t('notes'), value: <bdi className="whitespace-pre-line">{o.notes}</bdi> }] : []),
          ]}
        />
        <Lines order={o} />
        <p className="text-sm text-muted">{t('withoutTax')}</p>
      </article>
      {seesReceipts && (hasReceipts || isOpen || o.status === 'Closed') && <Receipts branchId={branchId} orderId={o.id} />}
      {step && (
        <StepDialog
          step={step}
          order={o}
          path={`${ordersPath(branchId)}/${o.id}`}
          etag={etag ?? undefined}
          onDone={(next) => {
            onChanged(step)(next);
            setStep(null);
          }}
          onReload={async () => {
            await onReload();
            setStep(null);
          }}
          onClose={() => setStep(null)}
        />
      )}
    </>
  );
}

function Lines({ order }: { order: Order }) {
  const { t } = useTranslation('purchaseOrders');
  const format = useFormatSettings();
  const number = (value: number) => formatNumber(value, format);
  const wasApproved = order.approvedAt !== null;
  return (
    <DataTable
      caption={t('lines')}
      rows={order.lines}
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
        { header: t('line.packs'), numeric: true, cell: (l) => number(l.orderedPacks) },
        { header: t('line.bonus'), numeric: true, cell: (l) => number(l.expectedBonusPacks) },
        { header: t('line.cost'), numeric: true, cell: (l) => <bdi>{formatMoney(l.expectedUnitCostPerPack, format, 4)}</bdi> },
        { header: t('line.amount'), numeric: true, cell: (l) => <bdi>{formatMoney(l.lineAmount, format)}</bdi> },
        ...(wasApproved
          ? [
              { header: t('line.received'), numeric: true, cell: (l: OrderLine) => (l.receivedBonusPacks > 0 ? t('line.withBonus', { packs: number(l.receivedPaidPacks), bonus: number(l.receivedBonusPacks) }) : number(l.receivedPaidPacks)) },
              { header: t('line.outstanding'), numeric: true, cell: (l: OrderLine) => number(l.outstandingPacks) },
            ]
          : []),
      ]}
    />
  );
}

/** The goods receipts of the order, drafts included. */
function Receipts({ branchId, orderId }: { branchId: string; orderId: string }) {
  const { t } = useTranslation('purchaseOrders');
  const format = useFormatSettings();
  const receipts = useQuery({
    queryKey: [...receiptsKey(branchId), 'list', { purchaseOrderId: orderId }],
    queryFn: () => apiFetch<Page<ReceiptListItem>>(withQuery(receiptsPath(branchId), { purchaseOrderId: orderId, pageSize: 100 })),
    staleTime: 0,
  });
  return (
    <div className="mt-8 print:hidden">
      <Section title={t('receipts.title')}>
        <QueryView query={receipts}>
          {(page) => (
            <DataTable
              caption={t('receipts.title')}
              rows={page.items}
              empty={t('receipts.empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (r) => (
                    <Link to={`${receiptsPage(branchId)}/${r.id}`} className="whitespace-nowrap text-accent underline">
                      {r.number ? <bdi dir="ltr">{r.number}</bdi> : t('receipts.draft', { date: formatDate(r.supplierDeliveryDate, format) })}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (r) => <ReceiptStatus status={r.status} /> },
                { header: t('receipts.postedOn'), cell: (r) => r.businessDate && <bdi>{formatDate(r.businessDate, format)}</bdi> },
                { header: t('total'), numeric: true, cell: (r) => <bdi>{formatMoney(r.totalNetAmount, format)}</bdi> },
              ]}
            />
          )}
        </QueryView>
      </Section>
    </div>
  );
}
