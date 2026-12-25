import { useTranslation } from 'react-i18next';
import { formatMoney, toWesternDigits } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { TextField } from '../../ui/Field';
import { piastres } from '../pos/pos';
import { isReference, type RefundInput } from './returns';

/** How the money goes back: in cash, and what is left on the card (US-06-23). */
export function RefundFields({ total, value, checked, onChange }: { total: number; value: RefundInput; checked: boolean; onChange: (value: RefundInput) => void }) {
  const { t } = useTranslation('returns');
  const format = useFormatSettings();
  const cash = value.cash.trim() === '' ? 0 : piastres(value.cash);
  const onCard = total - (cash ?? 0);
  const clean = (text: string) => toWesternDigits(text).replace(/\s/g, '');
  return (
    <div className="grid items-start gap-4 sm:grid-cols-2">
      <TextField label={t('refund.cash')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={12} error={cash === null || onCard < 0 ? 'SALES.AMOUNT_INVALID' : undefined} value={value.cash} onChange={(e) => onChange({ ...value, cash: clean(e.target.value) })} />
      {onCard > 0 && cash !== null && (
        <TextField
          label={t('refund.reference')}
          hint={t('refund.cardHelp', { amount: formatMoney(onCard / 100, format) })}
          dir="ltr"
          autoComplete="off"
          maxLength={40}
          error={!checked || isReference(value.reference) ? undefined : value.reference === '' ? 'SALES.CARD_REFERENCE_REQUIRED' : 'SALES.CARD_REFERENCE_INVALID'}
          value={value.reference}
          onChange={(e) => onChange({ ...value, reference: clean(e.target.value) })}
        />
      )}
    </div>
  );
}
