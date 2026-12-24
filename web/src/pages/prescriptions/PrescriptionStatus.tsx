import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Status } from './prescriptions';

const TONES = { Draft: 'neutral', PendingVerification: 'warning', Verified: 'good', PartiallyDispensed: 'good', FullyDispensed: 'neutral', Cancelled: 'danger', Expired: 'danger' } as const;

export function PrescriptionStatus({ status }: { status: Status }) {
  const { t } = useTranslation('prescriptions');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
