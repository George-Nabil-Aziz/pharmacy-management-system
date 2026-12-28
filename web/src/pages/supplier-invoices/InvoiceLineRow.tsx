import { memo, useState } from 'react';
import { useWatch, type Control, type UseFormRegister } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { TextField } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';
import type { InvoiceValues, LineValues } from './invoiceForm';
import type { InvoiceLine, SourceLine } from './invoices';
import { Variance } from './Variance';

interface Props {
  index: number;
  source: SourceLine;
  remaining: number;
  control: Control<InvoiceValues>;
  register: UseFormRegister<InvoiceValues>;
  /** From `errorCodes`. */
  errors: string;
  /** The line as the server calculated it; missing until it is saved. */
  saved: InvoiceLine | undefined;
}

/** A received line. Its inputs appear when it is ticked, so that a long list stays quick to read and to draw. */
export const InvoiceLineRow = memo(function InvoiceLineRow({ index, source, remaining, control, register, errors, saved }: Props) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const errorText = useErrorText();
  const included = useWatch({ control, name: `lines.${index}.included` });
  /** The amounts that no longer belong to what is typed. */
  const [outdated, setOutdated] = useState<InvoiceLine>();
  const codes = JSON.parse(errors) as Partial<Record<keyof LineValues | 'goodsReceiptLineId', string>>;
  const name = [names(source.medicine).primary, source.medicine.strengthText].filter(Boolean).join(' · ');
  const amounts = saved && saved !== outdated ? saved : undefined;
  const field = (field: 'invoicedPacks' | 'unitCostPerPack' | 'discountPercent') => ({ ...register(`lines.${index}.${field}`), error: codes[field] });
  return (
    <li className="border-b border-line px-3 py-3 last:border-b-0">
      <div role="group" aria-label={t('line.of', { name, batch: source.batchNumber })} onChange={() => setOutdated(saved)}>
        <label className="flex items-start gap-3">
          <input type="checkbox" className="mt-1 size-4 accent-accent" {...register(`lines.${index}.included`)} />
          <span>
            <bdi>{name}</bdi> <bdi dir="ltr" className="text-sm text-muted">{source.batchNumber}</bdi>
            <span className="block text-sm text-muted">
              {t('line.asReceived', {
                remaining: formatNumber(remaining, format), paid: formatNumber(source.paidPacks, format), cost: formatMoney(source.unitCostPerPack, format, 4), discount: formatNumber(source.discountPercent, format),
              })}
            </span>
          </span>
        </label>
        {codes.goodsReceiptLineId && (
          <p role="alert" className="text-sm text-danger">
            {errorText(codes.goodsReceiptLineId)}
          </p>
        )}
        {included && (
          <div className="mt-3 grid grid-cols-2 items-start gap-3 sm:grid-cols-4 lg:grid-cols-5">
            <TextField label={t('line.packs')} dir="ltr" inputMode="numeric" autoComplete="off" maxLength={6} {...field('invoicedPacks')} />
            <TextField label={t('line.cost')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={13} {...field('unitCostPerPack')} />
            <TextField label={t('line.discount')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={6} {...field('discountPercent')} />
            <dl className="lg:col-span-2">
              <dt className="mb-1 font-medium">{t('line.net')}</dt>
              <dd className="tabular-nums">
                {amounts ? (
                  <>
                    <bdi>{formatMoney(amounts.netAmount, format)}</bdi>
                    <span className="block text-sm text-muted">{t('line.taxOf', { rate: formatNumber(amounts.taxRate, format), amount: formatMoney(amounts.taxAmount, format) })}</span>
                    {amounts.difference && <Variance percent={amounts.priceVariancePercent} difference={amounts.difference} />}
                  </>
                ) : (
                  <span className="text-sm text-muted">{t('line.notSaved')}</span>
                )}
              </dd>
            </dl>
          </div>
        )}
      </div>
    </li>
  );
});
