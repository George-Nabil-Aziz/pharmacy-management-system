import { memo, useState } from 'react';
import type { UseFormRegister } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useErrorText } from '../../ui/useErrorText';
import { LineButton, LineField } from '../receipts/LineFields';
import type { OrderLine, OrderLineValues, OrderValues } from './orders';

/** Columns of a line on a wide screen, also for the headings above them. */
export const COLUMNS = 'lg:grid-cols-[minmax(12rem,3fr)_6rem_6rem_8rem_8rem_5rem]';

interface Props {
  index: number;
  lineKey: string;
  name: string;
  register: UseFormRegister<OrderValues>;
  /** From `errorCodes`. */
  errors: string;
  /** The line as the server calculated it; missing until it is saved. */
  saved: OrderLine | undefined;
  onRemove: (key: string) => void;
}

/** One ordered medicine. Like a line of a goods receipt it is drawn again only when something about it changes. */
export const OrderLineRow = memo(function OrderLineRow({ index, lineKey, name, register, errors, saved, onRemove }: Props) {
  const { t } = useTranslation('purchaseOrders');
  const format = useFormatSettings();
  const errorText = useErrorText();
  /** The amount that no longer belongs to what is typed. */
  const [outdated, setOutdated] = useState<OrderLine>();
  const codes = JSON.parse(errors) as Partial<Record<keyof OrderLineValues, string>>;
  const field = (field: keyof OrderLineValues) => ({ ...register(`lines.${index}.${field}`), error: codes[field] });
  return (
    <li className="border-b border-line px-3 py-3 last:border-b-0">
      <div role="group" aria-label={t('line.of', { number: index + 1, name })} onChange={() => setOutdated(saved)} className={`grid grid-cols-2 items-start gap-2 sm:grid-cols-3 ${COLUMNS}`}>
        <div className="col-span-full lg:col-span-1 lg:pt-1.5">
          <span className="text-sm text-muted">{formatNumber(index + 1, format)}.</span> <bdi>{name}</bdi>
          {codes.medicineId && (
            <p role="alert" className="text-sm text-danger">
              {errorText(codes.medicineId)}
            </p>
          )}
        </div>
        <LineField label={t('line.packs')} data-enter dir="ltr" inputMode="numeric" maxLength={6} {...field('orderedPacks')} />
        <LineField label={t('line.bonus')} data-enter dir="ltr" inputMode="numeric" maxLength={6} {...field('expectedBonusPacks')} />
        <LineField label={t('line.cost')} data-enter dir="ltr" inputMode="decimal" maxLength={13} {...field('expectedUnitCostPerPack')} />
        <dl className="lg:pt-1.5 lg:text-end">
          <dt className="mb-1 text-sm font-medium lg:sr-only">{t('line.amount')}</dt>
          <dd className="tabular-nums">{saved && saved !== outdated ? <bdi>{formatMoney(saved.lineAmount, format)}</bdi> : <span className="text-sm text-muted">{t('line.notSaved')}</span>}</dd>
        </dl>
        <div className="max-lg:col-span-full">
          <LineButton label={t('line.removeOf', { name })} onClick={() => onRemove(lineKey)}>
            {t('line.remove')}
          </LineButton>
        </div>
      </div>
    </li>
  );
});
