import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { BatchRef } from './reports';

const TONES = { Sellable: 'good', DoNotSellWindow: 'warning', Expired: 'danger', Quarantined: 'danger' } as const;

/** Whether a batch may be sold, and why not. */
export function StockClass({ value }: { value: BatchRef['class'] }) {
  const { t } = useTranslation('reports');
  return <Badge tone={TONES[value]}>{t(`classes.${value}`)}</Badge>;
}
