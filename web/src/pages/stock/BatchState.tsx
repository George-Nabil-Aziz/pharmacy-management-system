import { useTranslation } from 'react-i18next';
import { Badge } from '../../ui/Badge';
import type { Batch } from './stock';

const TONES = { Active: 'good', Depleted: 'neutral', DoNotSellWindow: 'warning', Expired: 'danger', Quarantined: 'danger' } as const;

/** Why a batch may not be sold now, or else its status. */
export function BatchState({ batch }: { batch: Pick<Batch, 'status' | 'ineligibleReason'> }) {
  const { t } = useTranslation('stock');
  const state = batch.ineligibleReason ?? batch.status;
  return <Badge tone={TONES[state]}>{t(`states.${state}`)}</Badge>;
}
