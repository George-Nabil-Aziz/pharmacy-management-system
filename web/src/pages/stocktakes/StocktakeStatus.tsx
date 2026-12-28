import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Stocktake } from './stocktakes';

const TONES = { Draft: 'neutral', Counting: 'warning', PendingApproval: 'warning', Posted: 'good', Cancelled: 'neutral' } as const;

export function StocktakeStatus({ status }: { status: Stocktake['status'] }) {
  const { t } = useTranslation('stocktakes');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
