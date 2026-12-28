import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { SupplierReturn } from './supplierReturns';

export function SupplierReturnStatus({ status }: { status: SupplierReturn['status'] }) {
  const { t } = useTranslation('supplierReturns');
  return <Badge tone={status === 'Posted' ? 'good' : 'warning'}>{t(`statuses.${status}`)}</Badge>;
}
