import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber, toWesternDigits } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { TextField } from '../../ui/Field';
import { poundsText } from '../cash/cash';
import { piastres, settle, type CardInput, type Payment } from './pos';

const MAX_CARDS = 3;

type Card = CardInput & { key: string };

interface Props {
  /** In piastres. */
  total: number;
  /** False while the total is being calculated again or the cart cannot be sold any more. */
  payable: boolean;
  busy: boolean;
  failure: unknown;
  notice: ReactNode;
  onPay: (payments: Payment[]) => void;
  onClose: () => void;
}

/** Cash with change, cards of a separate terminal, or both (US-06-13). Enter completes the sale once the payments cover the total. */
export function PaymentDialog({ total, payable, busy, failure, notice, onPay, onClose }: Props) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const [tendered, setTendered] = useState('');
  const [cards, setCards] = useState<Card[]>([]);
  const { due, change, problem, ready } = settle(total, tendered, cards);
  const money = (value: number) => <bdi>{formatMoney(value / 100, format)}</bdi>;
  const clean = (text: string) => toWesternDigits(text).replace(/\s/g, '');
  const edit = (key: string, values: Partial<Card>) => setCards(cards.map((c) => (c.key === key ? { ...c, ...values } : c)));

  const pay = () => {
    if (!ready || !payable || busy) return;
    onPay([
      ...cards.map((c) => ({ method: 'Card' as const, amount: poundsText(piastres(c.amount)!), terminalReference: c.reference, cardLast4: c.last4 || null })),
      ...(due > 0 ? [{ method: 'Cash' as const, tenderedAmount: poundsText(piastres(tendered)!) }] : []),
    ]);
  };
  return (
    <Dialog title={t('payment.title')} onClose={onClose}>
      <form
        noValidate
        onSubmit={(e) => {
          e.preventDefault();
          pay();
        }}
      >
        <div className="space-y-4">
          {notice}
          <ErrorAlert error={failure} />
          <p className="flex flex-wrap items-baseline justify-between gap-2">
            <span>{t('total')}</span>
            <strong className="text-3xl tabular-nums">{money(total)}</strong>
          </p>
          {total > 0 && (
            <>
              <TextField label={t('payment.cash')} data-autofocus dir="ltr" inputMode="decimal" autoComplete="off" maxLength={12} className="py-3 text-2xl" value={tendered} onChange={(e) => setTendered(clean(e.target.value))} />
              <div className="flex flex-wrap gap-2">
                <Button variant="secondary" disabled={due <= 0} onClick={() => setTendered(poundsText(due))}>
                  {t('payment.exact')}
                </Button>
                {cards.length < MAX_CARDS && (
                  <Button variant="secondary" onClick={() => setCards([...cards, { key: crypto.randomUUID(), amount: due > 0 ? poundsText(due) : '', reference: '', last4: '' }])}>
                    {t('payment.addCard')}
                  </Button>
                )}
              </div>
              {cards.map((card, i) => (
                <fieldset key={card.key} className="rounded-md border border-line p-3">
                  <legend className="px-1 font-medium">{t('payment.card', { number: formatNumber(i + 1, format) })}</legend>
                  <div className="grid items-start gap-3 sm:grid-cols-3">
                    <TextField label={t('payment.amount')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={12} value={card.amount} onChange={(e) => edit(card.key, { amount: clean(e.target.value) })} />
                    <TextField label={t('payment.reference')} dir="ltr" autoComplete="off" maxLength={40} autoFocus value={card.reference} onChange={(e) => edit(card.key, { reference: clean(e.target.value) })} />
                    <TextField label={t('payment.last4')} dir="ltr" inputMode="numeric" autoComplete="off" maxLength={4} value={card.last4} onChange={(e) => edit(card.key, { last4: clean(e.target.value) })} />
                  </div>
                  <Button variant="quiet" className="mt-2 px-2! py-1!" onClick={() => setCards(cards.filter((c) => c.key !== card.key))}>
                    {t('payment.removeCard')}
                  </Button>
                </fieldset>
              ))}
              {cards.length > 0 && <p className="text-sm text-muted">{t('payment.cardHelp')}</p>}
              <div role="status">
                {problem ? (
                  <ErrorAlert error={problem} />
                ) : (
                  <p className="flex flex-wrap items-baseline justify-between gap-2">
                    <span>{t(change < 0 ? 'payment.remaining' : 'payment.change')}</span>
                    <strong className={`text-4xl tabular-nums ${change < 0 ? 'text-danger' : ''}`}>{money(Math.abs(change))}</strong>
                  </p>
                )}
              </div>
            </>
          )}
          {!payable && !busy && <p role="status">{t('payment.notPayable')}</p>}
        </div>
        <DialogActions>
          <Button variant="secondary" onClick={onClose}>
            {t('payment.back')}
          </Button>
          <Button type="submit" busy={busy} disabled={!ready || !payable}>
            {t('payment.complete')}
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
