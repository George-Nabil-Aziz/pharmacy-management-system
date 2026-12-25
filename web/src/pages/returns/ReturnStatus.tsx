import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { ReturnLine, ReturnListItem } from './returns';

const TONES = { PendingApproval: 'warning', Completed: 'good', Rejected: 'danger' } as const;
const DISPOSITION_TONES = { PendingInspection: 'warning', Restocked: 'good', Discarded: 'danger' } as const;

export function ReturnStatus({ status }: { status: ReturnListItem['status'] }) {
  const { t } = useTranslation('returns');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}

export function DispositionBadge({ disposition }: { disposition: ReturnLine['disposition'] }) {
  const { t } = useTranslation('returns');
  return <Badge tone={DISPOSITION_TONES[disposition]}>{t(`dispositions.${disposition}`)}</Badge>;
}
