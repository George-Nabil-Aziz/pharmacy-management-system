import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Invoice } from './invoices';

const TONES = { Draft: 'warning', Posted: 'good', PartiallyPaid: 'good', Paid: 'neutral', Cancelled: 'danger' } as const;

export function InvoiceStatus({ status }: { status: Invoice['status'] }) {
  const { t } = useTranslation('supplierInvoices');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
