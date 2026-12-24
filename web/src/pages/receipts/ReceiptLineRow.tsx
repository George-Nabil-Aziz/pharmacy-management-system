import { memo, useId, useState, type InputHTMLAttributes, type Ref } from 'react';
import type { UseFormRegister, UseFormSetValue } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import { control } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';
import { COLUMNS } from './lineRow';
import type { LineValues, ReceiptValues } from './receiptForm';
import { readExpiry, showExpiry, type ReceiptLine } from './receipts';

interface Props {
  index: number;
  lineKey: string;
  name: string;
  register: UseFormRegister<ReceiptValues>;
  setValue: UseFormSetValue<ReceiptValues>;
  /** From `errorCodes`. */
  errors: string;
  /** The line as the server calculated it; missing until it is saved. */
  saved: ReceiptLine | undefined;
  hasDetails: boolean;
  onRemove: (key: string) => void;
}

/**
 * One received medicine. The inputs keep their own text and a line is drawn again only when something about it changes, so
 * typing stays fluent in a receipt of hundreds of lines.
 */
export const ReceiptLineRow = memo(function ReceiptLineRow({ index, lineKey, name, register, setValue, errors, saved, hasDetails, onRemove }: Props) {
  const { t } = useTranslation('receipts');
  const format = useFormatSettings();
  const errorText = useErrorText();
  /** The amounts that no longer belong to what is typed. */
  const [outdated, setOutdated] = useState<ReceiptLine>();
  const [details, setDetails] = useState(hasDetails);
  const codes = JSON.parse(errors) as Partial<Record<keyof LineValues, string>>;
  const error = (field: keyof LineValues) => codes[field];
  const field = (field: keyof LineValues) => ({ ...register(`lines.${index}.${field}`), error: error(field) });
  const expiry = field('expiryDate');
  const amounts = saved && saved !== outdated ? saved : undefined;
  const showDetails = details || Boolean(error('manufactureDate') ?? error('shelfLifeOverrideReason'));
  return (
    <li className="border-b border-line px-3 py-3 last:border-b-0">
      <div role="group" aria-label={t('line.of', { number: index + 1, name })} onChange={() => setOutdated(saved)} className={`grid grid-cols-2 items-start gap-2 sm:grid-cols-4 ${COLUMNS}`}>
        <div className="col-span-full lg:col-span-1 lg:pt-1.5">
          <span className="text-sm text-muted">{formatNumber(index + 1, format)}.</span> <bdi>{name}</bdi>
          {error('medicineId') && (
            <p role="alert" className="text-sm text-danger">
              {errorText(error('medicineId'))}
            </p>
          )}
        </div>
        <LineField label={t('line.batch')} data-enter dir="ltr" autoCapitalize="characters" maxLength={40} {...field('batchNumber')} />
        <LineField
          label={t('line.expiry')}
          data-enter
          dir="ltr"
          inputMode="numeric"
          placeholder={t('line.expiryFormat')}
          maxLength={10}
          {...expiry}
          onBlur={(e) => {
            const date = readExpiry(e.target.value);
            if (date) setValue(`lines.${index}.expiryDate`, showExpiry(date));
            return expiry.onBlur(e);
          }}
        />
        <LineField label={t('line.paid')} data-enter dir="ltr" inputMode="numeric" maxLength={6} {...field('paidPacks')} />
        <LineField label={t('line.bonus')} data-enter dir="ltr" inputMode="numeric" maxLength={6} {...field('bonusPacks')} />
        <LineField label={t('line.cost')} data-enter dir="ltr" inputMode="decimal" maxLength={13} {...field('unitCostPerPack')} />
        <LineField label={t('line.discount')} dir="ltr" inputMode="decimal" maxLength={6} {...field('discountPercent')} />
        <dl className="lg:pt-1.5 lg:text-end">
          <dt className="mb-1 text-sm font-medium lg:sr-only">{t('line.net')}</dt>
          <dd className="tabular-nums">{amounts ? <bdi>{formatMoney(amounts.netAmount, format)}</bdi> : <span className="text-sm text-muted">{t('line.notSaved')}</span>}</dd>
          {amounts && <dd className="text-sm text-muted">{t('line.units', { units: formatNumber(amounts.receivedBaseUnits, format) })}</dd>}
        </dl>
        <div className="flex flex-wrap gap-1 max-lg:col-span-full lg:flex-col">
          <LineButton label={t('line.moreOf', { name })} expanded={showDetails} onClick={() => setDetails(!details)}>
            {t('line.more')}
          </LineButton>
          <LineButton label={t('line.removeOf', { name })} onClick={() => onRemove(lineKey)}>
            {t('line.remove')}
          </LineButton>
        </div>
        {showDetails && (
          <div className="col-span-full grid items-start gap-2 sm:grid-cols-[12rem_1fr]">
            <LineField label={t('line.manufacture')} labelShown type="date" {...field('manufactureDate')} />
            <LineField label={t('line.reason')} labelShown dir="auto" maxLength={500} {...field('shelfLifeOverrideReason')} />
          </div>
        )}
      </div>
    </li>
  );
});

/** A narrow input; on a wide screen the heading of its column is visible instead of the label. */
function LineField({ label, labelShown = false, error, ...input }: { label: string; labelShown?: boolean; error?: string; ref?: Ref<HTMLInputElement> } & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  const errorText = useErrorText();
  return (
    <div className="min-w-0">
      <label htmlFor={id} className={`mb-1 block text-sm font-medium ${labelShown ? '' : 'lg:sr-only'}`}>
        {label}
      </label>
      <input id={id} autoComplete="off" aria-invalid={error ? true : undefined} aria-describedby={error ? `${id}-error` : undefined} className={`${control} px-2 py-1.5`} {...input} />
      {error && (
        <p id={`${id}-error`} role="alert" className="mt-1 text-sm text-danger">
          {errorText(error)}
        </p>
      )}
    </div>
  );
}

function LineButton({ label, expanded, onClick, children }: { label: string; expanded?: boolean; onClick: () => void; children: string }) {
  return (
    <Button variant="quiet" className="px-2! py-0.5! text-sm" aria-label={label} aria-expanded={expanded} onClick={onClick}>
      {children}
    </Button>
  );
}
