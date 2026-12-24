import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Cart } from '../../stores/cart';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DiscountText } from './CartLineRow';
import type { Quote } from './pos';

interface Props {
  cart: Cart;
  /** Missing until the server has calculated the first one. */
  quote: Quote | undefined;
  /** The amounts belong to the cart as it is now. */
  current: boolean;
  /** Why there are no amounts, unless a line shows it. */
  error: unknown;
  payable: boolean;
  busy: boolean;
  onPay: () => void;
  onDiscount?: () => void;
  onApproval: () => void;
  onClear?: () => void;
  onRetry: () => void;
}

/** What the cart costs and what is still missing before it can be paid. */
export function Totals({ cart, quote, current, error, payable, busy, onPay, onDiscount, onApproval, onClear, onRetry }: Props) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  const percent = (value: number) => formatNumber(value, format);
  const discounts = quote ? quote.lineDiscountTotal + quote.invoiceDiscountAmount : 0;
  const override = current ? quote?.requiredOverride : null;
  const empty = cart.lines.length === 0;
  return (
    <aside aria-label={t('totals')} className="space-y-4 rounded-md border border-line bg-surface p-4 lg:sticky lg:top-4">
      <dl aria-busy={!current && !empty} className={!current && !empty ? 'opacity-60' : ''}>
        <Row label={t('gross')}>{quote && money(quote.grossAmount)}</Row>
        {discounts > 0 && <Row label={t('discounts')}>{money(-discounts)}</Row>}
        <Row label={t('net')}>{quote && money(quote.netAmount)}</Row>
        <Row label={t('tax')}>{quote && money(quote.taxAmount)}</Row>
        <div className="mt-2 flex flex-wrap items-baseline justify-between gap-2 border-t border-line pt-2">
          <dt className="font-semibold">{t('total')}</dt>
          <dd role="status" className="text-3xl font-semibold tabular-nums">
            {quote && money(quote.totalAmount)}
          </dd>
        </div>
      </dl>
      {cart.invoiceDiscount && (
        <p className="text-sm">
          {t('saleDiscount')}: <DiscountText discount={cart.invoiceDiscount} />
        </p>
      )}
      {Boolean(error) && (
        <div className="space-y-2">
          <ErrorAlert error={error} />
          <Button variant="secondary" onClick={onRetry}>
            {t('common:retry')}
          </Button>
        </div>
      )}
      {current && quote?.warnings.map((code) => <ErrorAlert key={code} error={code} />)}
      {override && (
        <Alert tone="warning">
          <p>{t('approval.needed', { percent: percent(override.approvedDiscountPercent), limit: percent(quote!.discountLimitPercent) })}</p>
          <Button variant="secondary" className="mt-3 text-ink" onClick={onApproval}>
            {t('approval.request')}
          </Button>
        </Alert>
      )}
      {current && !override && cart.approval && quote && quote.discountPercent > quote.discountLimitPercent && (
        <p className="text-sm">{t('approval.given', { name: cart.approval.by, percent: percent(cart.approval.percent) })}</p>
      )}
      <Button className="w-full py-3! text-lg" disabled={!payable} busy={busy} onClick={onPay}>
        {t(busy ? 'sending' : 'pay')}
      </Button>
      {!empty && (onDiscount || onClear) && (
        <div className="flex flex-wrap gap-2">
          {onDiscount && (
            <Button variant="secondary" onClick={onDiscount}>
              {t('saleDiscount')}
            </Button>
          )}
          {onClear && (
            <Button variant="danger" onClick={onClear}>
              {t('clear')}
            </Button>
          )}
        </div>
      )}
      {quote && <p className="text-sm text-muted">{t(quote.pricesIncludeTax ? 'pricesWithTax' : 'pricesWithoutTax')}</p>}
    </aside>
  );
}

function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex justify-between gap-2">
      <dt>{label}</dt>
      <dd className="tabular-nums">{children}</dd>
    </div>
  );
}
