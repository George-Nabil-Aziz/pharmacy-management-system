import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Order } from './orders';

const TONES = { Draft: 'warning', Submitted: 'warning', Approved: 'good', PartiallyReceived: 'warning', Received: 'good', Closed: 'neutral', Cancelled: 'danger' } as const;

export function OrderStatus({ status }: { status: Order['status'] }) {
  const { t } = useTranslation('purchaseOrders');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
