import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { PaymentListItem } from './payments';

export function PaymentStatus({ status }: { status: PaymentListItem['status'] }) {
  const { t } = useTranslation('supplierPayments');
  return <Badge tone={status === 'Reversed' ? 'danger' : 'good'}>{t(`statuses.${status}`)}</Badge>;
}
