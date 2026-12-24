import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Sale } from './sales';

const TONES = { Completed: 'good', PartiallyReturned: 'warning', Returned: 'warning', Voided: 'danger' } as const;

export function SaleStatus({ status }: { status: Sale['status'] }) {
  const { t } = useTranslation('sales');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
