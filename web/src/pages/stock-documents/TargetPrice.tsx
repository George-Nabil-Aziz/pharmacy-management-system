import { useQuery } from '@tanstack/react-query';
import { useWatch, type Control } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatMoney } from '../../lib/format';
import { useDelayed } from '../../lib/useDelayed';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert } from '../../ui/Alert';
import { readExpiry } from '../receipts/receipts';
import type { DocumentValues } from './documentForm';
import { inventoryPath, type ReclassificationTarget } from './documents';

interface Props {
  branchId: string;
  index: number;
  /** The batch with the wrong label. */
  batchId: string;
  control: Control<DocumentValues>;
}

/** Says when the stock of a reclassification goes to a batch that is sold at another price, which nobody would notice otherwise. */
export function TargetPrice({ branchId, index, batchId, control }: Props) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const [number, date] = useWatch({ control, name: [`lines.${index}.batchNumber`, `lines.${index}.expiryDate`] });
  const expiry = date.trim() && readExpiry(date);
  const typed = expiry === null ? '' : withQuery('', { batchNumber: number.trim(), expiry });
  const query = useDelayed(typed);
  const { data: target } = useQuery({
    queryKey: [['branch', branchId], 'stock-documents', 'reclassification-target', batchId, query],
    queryFn: () => apiFetch<ReclassificationTarget>(`${inventoryPath(branchId)}/batches/${batchId}/reclassification-target${query}`),
    enabled: query !== '',
    staleTime: 0,
  });
  if (query !== typed || !target?.exists || target.targetPrice === target.currentPrice) return null;
  const price = formatMoney((target.targetPrice ?? target.currentPrice)!, format, 4);
  return (
    <div className="col-span-full">
      <Alert tone="warning">{t(target.targetPrice === null ? 'line.targetWithoutPrice' : 'line.targetPrice', { price })}</Alert>
    </div>
  );
}
