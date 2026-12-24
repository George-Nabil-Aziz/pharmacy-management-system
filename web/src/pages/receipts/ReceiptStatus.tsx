import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Receipt } from './receipts';

const TONES = { Draft: 'warning', Posted: 'good', Reversed: 'danger' } as const;

export function ReceiptStatus({ status }: { status: Receipt['status'] }) {
  const { t } = useTranslation('receipts');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
