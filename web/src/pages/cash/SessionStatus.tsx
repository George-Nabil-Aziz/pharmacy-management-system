import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { CashSession } from './cash';

export function SessionStatus({ session: { closing } }: { session: CashSession }) {
  const { t } = useTranslation('cash');
  return <Badge tone={!closing ? 'good' : closing.type === 'Forced' ? 'warning' : 'neutral'}>{t(`statuses.${!closing ? 'Open' : closing.type === 'Forced' ? 'Forced' : 'Closed'}`)}</Badge>;
}
