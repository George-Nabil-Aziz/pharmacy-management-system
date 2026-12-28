import { useTranslation } from 'react-i18next';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';

/** How far the price is from the receipt or the order, in percent; marked when that is more than the settings accept. */
export function Variance({ percent, flagged }: { percent: number | null; flagged: boolean }) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const text = percent === null ? t('variance.unknown') : <bdi dir="ltr">{`${percent > 0 ? '+' : ''}${formatNumber(percent, format)}%`}</bdi>;
  return flagged ? (
    <Badge tone="warning">
      {t('variance.price')} {text}
    </Badge>
  ) : (
    text
  );
}
