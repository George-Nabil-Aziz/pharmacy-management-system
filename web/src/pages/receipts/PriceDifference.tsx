import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { ReceiptLine } from './receipts';

/** How much more or less a pack costs than in the purchase order; nothing when it is the same. */
export function PriceDifference({ line }: { line: NonNullable<ReceiptLine['orderLine']> }) {
  const { t } = useTranslation('receipts');
  const format = useFormatSettings();
  const { priceDifference: amount, priceDifferencePercent: percent } = line;
  if (!amount || percent === null) return null;
  return (
    <span className={`block text-sm ${amount > 0 ? 'text-warning' : 'text-muted'}`}>
      {t(amount > 0 ? 'order.dearer' : 'order.cheaper', { amount: formatMoney(Math.abs(amount), format, 4), percent: formatNumber(Math.abs(percent), format) })}
    </span>
  );
}
