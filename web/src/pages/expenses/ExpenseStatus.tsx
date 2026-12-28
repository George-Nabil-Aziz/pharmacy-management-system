import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Expense } from './expenses';

export function ExpenseStatus({ status }: { status: Expense['status'] }) {
  const { t } = useTranslation('expenses');
  return <Badge tone={status === 'Approved' ? 'good' : 'danger'}>{t(`statuses.${status}`)}</Badge>;
}
