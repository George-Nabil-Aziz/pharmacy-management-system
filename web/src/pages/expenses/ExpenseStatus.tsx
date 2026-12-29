import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Expense } from './expenses';

const TONES = { PendingApproval: 'warning', Approved: 'good', Rejected: 'danger', Reversed: 'danger' } as const;

export function ExpenseStatus({ status }: { status: Expense['status'] }) {
  const { t } = useTranslation('expenses');
  return <Badge tone={TONES[status]}>{t(`statuses.${status}`)}</Badge>;
}
