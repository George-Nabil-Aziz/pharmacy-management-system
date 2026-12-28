import { useTranslation } from 'react-i18next';
import { formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Invoice } from './invoices';

/** The amounts as the server calculated them, beside the total on the paper of the supplier. */
export function InvoiceTotals({ invoice: i }: { invoice: Invoice }) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const difference = i.supplierStatedTotal - i.totalAmount;
  const rows: [label: string, amount: number, strong?: boolean][] = [
    ['subtotal', i.subtotalNet],
    ...(i.headerDiscountAmount > 0 ? ([['headerDiscount', -i.headerDiscountAmount]] as [string, number][]) : []),
    ['tax', i.taxAmount],
    ['total', i.totalAmount, true],
    ['statedTotal', i.supplierStatedTotal],
    ...(Math.abs(difference) >= 0.005 ? ([['difference', difference]] as [string, number][]) : []),
    ...(i.status === 'Posted' || i.status === 'PartiallyPaid' || i.status === 'Paid' ? ([['paid', i.paidAmount], ['outstanding', i.outstandingAmount, true]] as [string, number, boolean?][]) : []),
  ];
  return (
    <dl className="grid max-w-md grid-cols-[1fr_auto] gap-x-6 gap-y-1 rounded-md border border-line bg-surface p-4">
      {rows.map(([label, amount, strong]) => (
        <div key={label} className={`contents ${strong ? 'font-semibold' : ''}`}>
          <dt>{t(label)}</dt>
          <dd className="text-end tabular-nums">
            <bdi>{formatMoney(amount, format)}</bdi>
          </dd>
        </div>
      ))}
    </dl>
  );
}
