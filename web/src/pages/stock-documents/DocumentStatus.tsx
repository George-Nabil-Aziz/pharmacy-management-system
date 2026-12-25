import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { StockDocument } from './documents';

const TONES = { Draft: 'neutral', PendingApproval: 'warning', Posted: 'good', Rejected: 'danger' } as const;

export function DocumentStatus({ status }: { status: StockDocument['status'] }) {
  const { t } = useTranslation('stockDocuments');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
