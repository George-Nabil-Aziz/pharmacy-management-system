import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printPage } from '../../lib/print';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { Facts } from '../../ui/Section';
import { useUserNames } from '../users/users';
import { CancelInvoiceDialog } from './CancelInvoiceDialog';
import { invoicesPath, type Invoice, type InvoiceLine } from './invoices';
import { InvoiceStatus } from './InvoiceStatus';
import { InvoiceTotals } from './InvoiceTotals';
import { Variance } from './Variance';

interface Props {
  branchId: string;
  invoice: Invoice;
  /** What happened a moment ago on this page. */
  message: 'posted' | 'cancelled' | null;
  onFinished: (record: Versioned<Invoice>) => void;
  onReload: () => unknown;
}

const link = 'text-accent underline print:text-inherit print:no-underline';

/** A supplier invoice that is not edited any more, with the result of the matching; also what is printed (US-05-14). */
export function InvoiceView({ branchId, invoice: i, message, onFinished, onReload }: Props) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const canManage = useCan('procurement.supplier-invoices.manage');
  const branch = useSession((s) => s.me!.branches.find((b) => b.id === branchId));
  const supplierPath = useEntityPath()({ type: 'Supplier', id: i.supplier.id });
  const userName = useUserNames();
  const [cancelling, setCancelling] = useState(false);
  const title = i.number ?? t('draftOf', { number: i.supplierInvoiceNumber });
  const supplier = <bdi>{localName(i.supplier, format.language)}</bdi>;
  const person = (id: string | null) => id && userName && <bdi>{userName(id)}</bdi>;
  const moment = (at: string, by: string | null) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi> <span className="block">{person(by)}</span>
    </>
  );
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={title} description={<InvoiceStatus status={i.status} />}>
          <Button variant="secondary" onClick={() => printPage('A4')}>
            {t('print')}
          </Button>
          {canManage && i.status === 'Posted' && (
            <Button variant="danger" onClick={() => setCancelling(true)}>
              {t('cancel.posted')}
            </Button>
          )}
        </PageHeader>
        <div className="mb-4 space-y-3 empty:hidden">
          {message && <Alert>{t(`messages.${message}`)}</Alert>}
          {canManage && (i.status === 'PartiallyPaid' || i.status === 'Paid') && <p className="text-muted">{t('cancel.paid')}</p>}
        </div>
      </div>
      <article aria-label={title} className="print-area space-y-4">
        <header className="hidden print:block">
          <p className="font-semibold">
            <bdi>{branch?.name}</bdi>
          </p>
          <h2 className="text-lg font-semibold">
            {t('document')} <bdi dir="ltr">{i.number}</bdi> ({t(`statuses.${i.status}`)})
          </h2>
        </header>
        <Facts
          items={[
            {
              label: t('supplier'),
              value: supplierPath ? (
                <Link to={supplierPath} className={link}>
                  {supplier}
                </Link>
              ) : (
                supplier
              ),
            },
            { label: t('supplierNumber'), value: <bdi dir="ltr">{i.supplierInvoiceNumber}</bdi> },
            { label: t('invoiceDate'), value: <bdi>{formatDate(i.invoiceDate, format)}</bdi> },
            { label: t('dueDate'), value: <bdi>{formatDate(i.dueDate, format)}</bdi> },
            ...(i.postedAt ? [{ label: t('postedAt'), value: moment(i.postedAt, i.postedBy) }] : []),
            { label: t('matching'), value: t(i.hasVariance ? 'matchDiffers' : 'matchFits') },
            ...(i.varianceReason
              ? [
                  {
                    label: t('varianceReason'),
                    value: (
                      <>
                        <bdi>{i.varianceReason}</bdi> <span className="block">{person(i.varianceApprovedBy)}</span>
                      </>
                    ),
                  },
                ]
              : []),
            ...(i.cancelledAt
              ? [
                  { label: t('cancel.at'), value: moment(i.cancelledAt, i.cancelledBy) },
                  { label: t('cancel.reason'), value: <bdi>{i.cancellationReason}</bdi> },
                ]
              : []),
            ...(i.notes ? [{ label: t('notes'), value: <bdi className="whitespace-pre-line">{i.notes}</bdi> }] : []),
          ]}
        />
        <Lines branchId={branchId} lines={i.lines} />
        <InvoiceTotals invoice={i} />
      </article>
      {cancelling && (
        <CancelInvoiceDialog
          invoice={i}
          path={`${invoicesPath(branchId)}/${i.id}`}
          onClose={() => setCancelling(false)}
          onCancelled={(record) => {
            setCancelling(false);
            onFinished(record);
          }}
          onReload={async () => {
            await onReload();
            setCancelling(false);
          }}
        />
      )}
    </>
  );
}

function Lines({ branchId, lines }: { branchId: string; lines: InvoiceLine[] }) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const entityPath = useEntityPath();
  const number = (value: number) => formatNumber(value, format);
  const cost = (value: number) => <bdi>{formatMoney(value, format, 4)}</bdi>;
  return (
    <DataTable
      caption={t('lines')}
      rows={lines}
      empty={t('nothingReceived')}
      columns={[
        {
          header: t('medicine'),
          cell: (l) => (
            <>
              <MedicineName medicine={l.medicine} /> <bdi dir="ltr" className="text-sm">{l.batchNumber}</bdi>
            </>
          ),
        },
        {
          header: t('receipt'),
          cell: (l) => {
            const path = entityPath({ type: 'GoodsReceipt', id: l.receiptId }, branchId);
            const receipt = <bdi dir="ltr">{l.receiptNumber}</bdi>;
            return path ? (
              <Link to={path} className={`whitespace-nowrap ${link}`}>
                {receipt}
              </Link>
            ) : (
              receipt
            );
          },
        },
        { header: t('line.packs'), numeric: true, cell: (l) => number(l.invoicedPacks) },
        { header: t('line.cost'), numeric: true, cell: (l) => cost(l.unitCostPerPack) },
        { header: t('line.receiptCost'), numeric: true, cell: (l) => cost(l.receiptUnitCostPerPack) },
        // Only for goods that were ordered.
        ...(lines.some((l) => l.poUnitCostPerPack !== null) ? [{ header: t('line.orderCost'), numeric: true, cell: (l: InvoiceLine) => l.poUnitCostPerPack !== null && cost(l.poUnitCostPerPack) }] : []),
        { header: t('variance.column'), numeric: true, cell: (l) => <Variance percent={l.priceVariancePercent} difference={l.difference} /> },
        { header: t('line.discount'), numeric: true, cell: (l) => number(l.discountPercent) },
        { header: t('line.receiptDiscount'), numeric: true, cell: (l) => number(l.receiptDiscountPercent) },
        { header: t('line.net'), numeric: true, cell: (l) => <bdi>{formatMoney(l.netAmount, format)}</bdi> },
        { header: t('line.taxRate'), numeric: true, cell: (l) => number(l.taxRate) },
        { header: t('tax'), numeric: true, cell: (l) => <bdi>{formatMoney(l.taxAmount, format)}</bdi> },
      ]}
    />
  );
}
