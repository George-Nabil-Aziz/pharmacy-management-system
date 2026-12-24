import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { User } from './users';

const TONES = { Active: 'good', Invited: 'neutral', Locked: 'warning', Deactivated: 'danger' } as const;

export function UserStatus({ status }: { status: User['status'] }) {
  const { t } = useTranslation('users');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
