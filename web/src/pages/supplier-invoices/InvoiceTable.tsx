import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDate, formatMoney } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { DataTable } from '../../ui/DataTable';
import { invoicesPage, type InvoiceListItem } from './invoices';
import { InvoiceStatus } from './InvoiceStatus';

/** Supplier invoices, in their list and on the receipt they belong to. */
export function InvoiceTable({ branchId, caption, empty, invoices }: { branchId: string; caption: string; empty: string; invoices: InvoiceListItem[] }) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  return (
    <DataTable
      caption={caption}
      rows={invoices}
      empty={empty}
      columns={[
        {
          header: t('supplierNumber'),
          cell: (i) => (
            <Link to={`${invoicesPage(branchId)}/${i.id}`} className="text-accent underline">
              <bdi dir="ltr">{i.supplierInvoiceNumber}</bdi>
            </Link>
          ),
        },
        { header: t('number'), cell: (i) => i.number && <bdi dir="ltr" className="whitespace-nowrap">{i.number}</bdi> },
        {
          header: t('common:status'),
          cell: (i) => (
            <div className="flex flex-wrap gap-1">
              <InvoiceStatus status={i.status} />
              {i.hasVariance && <Badge tone="warning">{t('differs')}</Badge>}
            </div>
          ),
        },
        { header: t('supplier'), cell: (i) => <bdi>{localName(i.supplier, format.language)}</bdi> },
        { header: t('invoiceDate'), cell: (i) => <bdi>{formatDate(i.invoiceDate, format)}</bdi> },
        {
          header: t('dueDate'),
          cell: (i) => (
            <>
              <bdi>{formatDate(i.dueDate, format)}</bdi> {i.isOverdue && <Badge tone="danger">{t('overdue')}</Badge>}
            </>
          ),
        },
        { header: t('total'), numeric: true, cell: (i) => <bdi>{formatMoney(i.totalAmount, format)}</bdi> },
        { header: t('outstanding'), numeric: true, cell: (i) => <bdi>{formatMoney(i.outstandingAmount, format)}</bdi> },
      ]}
    />
  );
}
