import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber, toWesternDigits } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { TextField } from '../../ui/Field';
import { piastres } from '../pos/pos';
import { isReference, splitOverCards, type RefundableCard, type RefundInput } from './returns';

/** How the money goes back: in cash, and what is left on the cards that paid, each with its own reference (US-06-23). */
export function RefundFields({ total, cards, value, checked, onChange }: { total: number; cards: RefundableCard[]; value: RefundInput; checked: boolean; onChange: (value: RefundInput) => void }) {
  const { t } = useTranslation('returns');
  const format = useFormatSettings();
  const cash = value.cash.trim() === '' ? 0 : piastres(value.cash);
  const onCard = total - (cash ?? 0);
  const clean = (text: string) => toWesternDigits(text).replace(/\s/g, '');
  /** With several cards the amount is in the label, because an error takes the place of the hint. */
  const label = (index: number, amount: string, last4: string | null) =>
    cards.length < 2 ? t('refund.reference') : t(last4 ? 'refund.referenceOfEnding' : 'refund.referenceOf', { number: formatNumber(index + 1, format), amount, last4 });
  const type = (index: number, text: string) => onChange({ ...value, references: Array.from({ length: Math.max(value.references.length, index + 1) }, (_, i) => (i === index ? clean(text) : (value.references[i] ?? ''))) });
  return (
    <div className="grid items-start gap-4 sm:grid-cols-2">
      <TextField label={t('refund.cash')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={12} error={cash === null || onCard < 0 ? 'SALES.AMOUNT_INVALID' : undefined} value={value.cash} onChange={(e) => onChange({ ...value, cash: clean(e.target.value) })} />
      {onCard > 0 &&
        cash !== null &&
        splitOverCards(onCard, cards).map(({ index, amount: part, cardLast4 }) => {
          const amount = formatMoney(part / 100, format);
          const reference = value.references[index] ?? '';
          return (
            <TextField
              key={index}
              label={label(index, amount, cardLast4)}
              hint={t('refund.cardHelp', { amount })}
              dir="ltr"
              autoComplete="off"
              maxLength={40}
              error={!checked || isReference(reference) ? undefined : reference === '' ? 'SALES.CARD_REFERENCE_REQUIRED' : 'SALES.CARD_REFERENCE_INVALID'}
              value={reference}
              onChange={(e) => type(index, e.target.value)}
            />
          );
        })}
    </div>
  );
}
