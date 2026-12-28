import { useTranslation } from 'react-i18next';
import { formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';

/** Who owes whom, in words: a minus sign alone is easily overlooked. Positive when the pharmacy owes the supplier. */
export function Owed({ value }: { value: number }) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  if (value === 0) return <span>{t('owed.nothing')}</span>;
  return (
    <span className="whitespace-nowrap">
      {t(value > 0 ? 'owed.byUs' : 'owed.toUs')} <bdi>{formatMoney(Math.abs(value), format)}</bdi>
    </span>
  );
}
