import { useTranslation } from 'react-i18next';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import type { Difference } from './invoices';

/** How far a line is from the receipt or the order, in percent; with `difference` it says what is beyond the settings: the price, the discount or both. */
export function Variance({ percent, difference }: { percent: number | null; difference: Difference | null }) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const text = percent === null ? t('variance.unknown') : <bdi dir="ltr">{`${percent > 0 ? '+' : ''}${formatNumber(percent, format)}%`}</bdi>;
  return difference ? (
    <Badge tone="warning">
      {t(`variance.${difference}`)} {text}
    </Badge>
  ) : (
    text
  );
}
