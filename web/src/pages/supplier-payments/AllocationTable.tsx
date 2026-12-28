import { useTranslation } from 'react-i18next';
import { formatDate, formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { DataTable } from '../../ui/DataTable';
import { control } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';
import type { OpenInvoice, Typed } from './payments';

interface Props {
  invoices: OpenInvoice[];
  typed: Typed;
  /** Error codes by invoice. */
  errors: Record<string, string>;
  onChange: (typed: Typed) => void;
}

/** The open invoices of a supplier, the oldest due date first, with the amount that each of them gets. */
export function AllocationTable({ invoices, typed, errors, onChange }: Props) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const errorText = useErrorText();
  return (
    <DataTable
      caption={t('invoices')}
      rows={invoices}
      empty={t('noInvoices')}
      columns={[
        {
          header: t('invoice'),
          cell: (i) => (
            <>
              <bdi dir="ltr">{i.supplierInvoiceNumber}</bdi>
              <span className="block text-sm whitespace-nowrap text-muted">
                <bdi dir="ltr">{i.number}</bdi>
              </span>
            </>
          ),
        },
        {
          header: t('dueDate'),
          cell: (i) => (
            <>
              <bdi>{formatDate(i.dueDate, format)}</bdi> {i.isOverdue && <Badge tone="danger">{t('overdue')}</Badge>}
            </>
          ),
        },
        { header: t('outstanding'), numeric: true, cell: (i) => <bdi>{formatMoney(i.outstandingAmount, format)}</bdi> },
        {
          header: t('toPay'),
          cell: (i) => (
            <>
              <input
                aria-label={t('toPayOf', { number: i.supplierInvoiceNumber })}
                aria-invalid={errors[i.id] ? true : undefined}
                aria-describedby={errors[i.id] ? `allocation-${i.id}` : undefined}
                dir="ltr"
                inputMode="decimal"
                autoComplete="off"
                maxLength={12}
                className={`${control} w-32!`}
                value={typed[i.id] ?? ''}
                onChange={(e) => onChange({ ...typed, [i.id]: e.target.value })}
              />
              {errors[i.id] && (
                <p id={`allocation-${i.id}`} role="alert" className="mt-1 max-w-48 text-sm text-danger">
                  {errorText(errors[i.id])}
                </p>
              )}
            </>
          ),
        },
      ]}
    />
  );
}
