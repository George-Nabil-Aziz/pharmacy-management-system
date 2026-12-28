import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetchWithEtag } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printPage } from '../../lib/print';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { Facts } from '../../ui/Section';
import { invoicesPage } from '../supplier-invoices/invoices';
import { ReceiptInvoices } from '../supplier-invoices/ReceiptInvoices';
import { useUserNames } from '../users/users';
import { OrderLink } from './OrderLink';
import { PriceDifference } from './PriceDifference';
import { receiptsPath, showExpiry, type Receipt, type ReceiptLine } from './receipts';
import { InvoicingBadge, ReceiptStatus } from './ReceiptStatus';
import { ReverseDialog } from './ReverseDialog';

interface Props {
  branchId: string;
  receipt: Receipt;
  /** Posted a moment ago on this page. */
  posted: boolean;
  onSaved: (record: Versioned<Receipt>) => void;
}

/** A goods receipt that is not edited any more, with its batches; also what is printed (US-05-08-AC2). */
export function ReceiptView({ branchId, receipt: r, posted, onSaved }: Props) {
  const { t } = useTranslation(['receipts', 'supplierInvoices']);
  const format = useFormatSettings();
  const canReverse = useCan('procurement.receipts.reverse');
  const seesInvoices = useCan('procurement.supplier-invoices.read');
  const canInvoice = useCan('procurement.supplier-invoices.manage');
  const branch = useSession((s) => s.me!.branches.find((b) => b.id === branchId));
  const supplierPath = useEntityPath()({ type: 'Supplier', id: r.supplier.id });
  const userName = useUserNames();
  const [reversing, setReversing] = useState(false);
  const title = r.number ?? t('draftOf', { date: formatDate(r.supplierDeliveryDate, format) });
  const supplier = <bdi>{localName(r.supplier, format.language)}</bdi>;
  const moment = (at: string, by: string | null) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi> {by && userName && <span className="block"><bdi>{userName(by)}</bdi></span>}
    </>
  );
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={title} description={<ReceiptStatus status={r.status} />}>
          <Button variant="secondary" onClick={() => printPage('A4')}>
            {t('print')}
          </Button>
          {canInvoice && (r.invoicingStatus === 'NotInvoiced' || r.invoicingStatus === 'PartiallyInvoiced') && (
            <ButtonLink to={`${invoicesPage(branchId)}/new?supplierId=${r.supplier.id}&receiptId=${r.id}`}>{t('supplierInvoices:invoiceReceipt')}</ButtonLink>
          )}
          {canReverse && r.status === 'Posted' && (
            <Button variant="danger" onClick={() => setReversing(true)}>
              {t('reverse.open')}
            </Button>
          )}
        </PageHeader>
        <div className="mb-4 empty:hidden">{posted && r.status === 'Posted' && <Alert>{t('messages.posted')}</Alert>}</div>
      </div>
      <article aria-label={title} className="print-area space-y-4">
        <header className="hidden print:block">
          <p className="font-semibold">
            <bdi>{branch?.name}</bdi>
          </p>
          <h2 className="text-lg font-semibold">
            {t('document')} <bdi dir="ltr">{r.number}</bdi> {r.status !== 'Posted' && <>({t(`statuses.${r.status}`)})</>}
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
            ...(r.purchaseOrder ? [{ label: t('order.title'), value: <OrderLink order={r.purchaseOrder} /> }] : []),
            { label: t('deliveryNote'), value: r.supplierDeliveryNoteNumber ? <bdi dir="ltr">{r.supplierDeliveryNoteNumber}</bdi> : t('notRecorded') },
            { label: t('invoiceReference'), value: r.supplierInvoiceReference ? <bdi dir="ltr">{r.supplierInvoiceReference}</bdi> : t('notRecorded') },
            { label: t('deliveryDate'), value: <bdi>{formatDate(r.supplierDeliveryDate, format)}</bdi> },
            ...(r.postedAt ? [{ label: t('postedAt'), value: moment(r.postedAt, r.postedBy) }] : []),
            ...(r.reversedAt
              ? [
                  { label: t('reverse.at'), value: moment(r.reversedAt, r.reversedBy) },
                  { label: t('reverse.reason'), value: <bdi>{r.reversalReason}</bdi> },
                ]
              : []),
            ...(seesInvoices && r.invoicingStatus ? [{ label: t('supplierInvoices:invoicing'), value: <InvoicingBadge status={r.invoicingStatus} /> }] : []),
            { label: t('total'), value: <bdi className="font-semibold">{formatMoney(r.totalNetAmount, format)}</bdi> },
            ...(r.notes ? [{ label: t('notes'), value: <bdi className="whitespace-pre-line">{r.notes}</bdi> }] : []),
          ]}
        />
        <Lines lines={r.lines} withInvoiced={seesInvoices && r.invoicingStatus !== null} />
        <p className="text-sm text-muted">{t('withoutTax')}</p>
      </article>
      {seesInvoices && r.invoicingStatus && (
        <div className="mt-8 print:hidden">
          <ReceiptInvoices branchId={branchId} receiptId={r.id} />
        </div>
      )}
      {reversing && (
        <ReverseDialog
          receipt={r}
          path={`${receiptsPath(branchId)}/${r.id}`}
          onClose={() => setReversing(false)}
          onReversed={(record) => {
            onSaved(record);
            setReversing(false);
          }}
          onReload={async () => onSaved(await apiFetchWithEtag<Receipt>(`${receiptsPath(branchId)}/${r.id}`))}
        />
      )}
    </>
  );
}

function Lines({ lines, withInvoiced }: { lines: ReceiptLine[]; withInvoiced: boolean }) {
  const { t } = useTranslation(['receipts', 'supplierInvoices']);
  const format = useFormatSettings();
  const number = (value: number) => formatNumber(value, format);
  return (
    <DataTable
      caption={t('lines')}
      rows={lines}
      empty={t('noLines')}
      columns={[
        {
          header: t('medicine'),
          cell: (l) => (
            <>
              <MedicineName medicine={l.medicine} />
              <bdi dir="ltr" className="text-sm">
                {l.medicine.strengthText}
              </bdi>
              {l.shelfLifeOverrideBy && (
                <span className="block min-w-56 text-sm print:min-w-0">
                  {t('line.accepted', { days: number(l.remainingShelfLifeDays ?? 0) })} <bdi>{l.shelfLifeOverrideReason}</bdi>
                </span>
              )}
            </>
          ),
        },
        { header: t('line.batch'), cell: (l) => <bdi dir="ltr">{l.batchNumber}</bdi> },
        { header: t('line.expiry'), cell: (l) => <bdi dir="ltr">{showExpiry(l.expiryDate)}</bdi> },
        { header: t('line.paid'), numeric: true, cell: (l) => number(l.paidPacks) },
        ...(lines.some((l) => l.orderLine) ? [{ header: t('order.outstandingColumn'), numeric: true, cell: (l: ReceiptLine) => l.orderLine && number(l.orderLine.outstandingPacks) }] : []),
        ...(withInvoiced ? [{ header: t('supplierInvoices:invoicedPacks'), numeric: true, cell: (l: ReceiptLine) => number(l.invoicedPaidPacks) }] : []),
        { header: t('line.bonus'), numeric: true, cell: (l) => number(l.bonusPacks) },
        { header: t('line.unitsColumn'), numeric: true, cell: (l) => number(l.receivedBaseUnits) },
        { header: t('line.cost'), numeric: true, cell: (l) => <><bdi>{formatMoney(l.unitCostPerPack, format, 4)}</bdi>{l.orderLine && <PriceDifference line={l.orderLine} />}</> },
        { header: t('line.discount'), numeric: true, cell: (l) => number(l.discountPercent) },
        { header: t('line.net'), numeric: true, cell: (l) => <bdi>{formatMoney(l.netAmount, format)}</bdi> },
        { header: t('line.unitCost'), numeric: true, cell: (l) => <bdi>{formatMoney(l.effectiveUnitCost, format, 4)}</bdi> },
      ]}
    />
  );
}
