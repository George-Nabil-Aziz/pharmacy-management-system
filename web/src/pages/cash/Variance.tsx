import { useTranslation } from 'react-i18next';
import { formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';

/** The difference in words, because a minus sign is easily missed: missing, too much or none. */
export function Variance({ value }: { value: number }) {
  const { t } = useTranslation('cash');
  const format = useFormatSettings();
  if (value === 0) return t('noVariance');
  return <span className={value < 0 ? 'text-danger' : 'text-warning'}>{t(value < 0 ? 'missing' : 'surplus', { amount: formatMoney(Math.abs(value), format) })}</span>;
}
