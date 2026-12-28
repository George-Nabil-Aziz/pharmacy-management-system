import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Receipt } from './receipts';

const TONES = { Draft: 'warning', Posted: 'good', Reversed: 'danger' } as const;

const INVOICING_TONES = { NotInvoiced: 'neutral', PartiallyInvoiced: 'warning', FullyInvoiced: 'good' } as const;

/** How much of a receipt the supplier has charged for. */
export function InvoicingBadge({ status }: { status: NonNullable<Receipt['invoicingStatus']> }) {
  const { t } = useTranslation('supplierInvoices');
  return <Badge tone={INVOICING_TONES[status]}>{t(`invoicingStatuses.${status}`)}</Badge>;
}

export function ReceiptStatus({ status }: { status: Receipt['status'] }) {
  const { t } = useTranslation('receipts');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
