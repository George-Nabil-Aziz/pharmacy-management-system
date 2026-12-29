import { useId, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { readQuantity, type CartLine, type Discount, type Unit } from '../../stores/cart';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { CheckboxField, control } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { useErrorText } from '../../ui/useErrorText';
import { showExpiry } from '../receipts/receipts';
import type { QuoteLine } from './pos';
import { ClassBadges } from './PosSearch';

interface Props {
  line: CartLine;
  number: number;
  /** What the server calculated for it: several parts when its batches have different prices. */
  parts: QuoteLine[];
  /** The parts belong to an earlier state of the cart. */
  outdated: boolean;
  /** Why it cannot be sold like this: an error code or a finished sentence. */
  problems: string[];
  disabled: boolean;
  /** It may only be sold for a prescription. */
  lacksPrescription: boolean;
  /** Base units above what remains of the prescription; the pharmacist must accept them. */
  excess: number;
  onRounding: (accepted: boolean) => void;
  /** Hidden for users who may not give one. */
  onDiscount?: () => void;
  /** Hidden for users who may not pick one. */
  onBatch?: () => void;
  onQuantity: (quantity: number) => void;
  onUnit: (unit: Unit) => void;
  onRemove: () => void;
  /** Enter in the quantity: back to the search. */
  onDone: () => void;
}

export function CartLineRow({ line, number, parts, outdated, problems, disabled, lacksPrescription, excess, onRounding, onDiscount, onBatch, onQuantity, onUnit, onRemove, onDone }: Props) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const { medicine: m } = line;
  const name = useMedicineNames()(m).primary;
  const id = useId();
  /** What is typed while it is no valid quantity; otherwise the quantity of the cart is shown. */
  const [typed, setTyped] = useState<string | null>(null);
  const [wrong, setWrong] = useState(false);
  const unitName = localName({ nameEn: m.baseUnitNameEn, nameAr: m.baseUnitNameAr }, format.language);

  const type = (text: string) => {
    const quantity = readQuantity(text);
    setTyped(quantity === null ? text : null);
    setWrong(quantity === null && text.trim() !== '');
    if (quantity !== null) onQuantity(quantity);
  };
  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
      e.preventDefault();
      const next = line.quantity + (e.key === 'ArrowUp' ? 1 : -1);
      if (next >= 1 && next <= 9_999) type(String(next));
    } else if (e.key === 'Delete' && e.ctrlKey) {
      e.preventDefault();
      onRemove();
    } else if (e.key === 'Enter') {
      e.preventDefault();
      if (typed === null) onDone();
    }
  };
  const allProblems = [...(wrong ? ['SALES.INVALID_QUANTITY'] : []), ...problems];
  return (
    <li role="group" aria-label={t('lineOf', { number: formatNumber(number, format), name })} className="border-b border-line px-3 py-3 last:border-b-0">
      <div className="grid grid-cols-2 items-start gap-3 sm:grid-cols-[minmax(0,1fr)_8rem_5.5rem_8rem]">
        <div className="col-span-full min-w-0 sm:col-span-1">
          <MedicineName medicine={m} />
          <p className={`text-sm text-muted ${outdated ? 'opacity-60' : ''}`}>
            {parts.length > 0
              ? parts.map((p, i) => (
                  <span key={i} className="block">
                    {parts.length > 1 && <>{formatNumber(p.quantity, format)} × </>}
                    <bdi>{formatMoney(p.unitPrice, format, 4)}</bdi> / <bdi>{p.unit === 'Pack' ? t('pack') : unitName}</bdi>
                  </span>
                ))
              : ' '}
          </p>
          <p className="flex flex-wrap items-center gap-2 empty:hidden">
            <ClassBadges medicine={m} />
            {lacksPrescription && <Badge tone="danger">{t('prescriptionRequired')}</Badge>}
          </p>
          {line.prescription && (
            <p className="text-sm">
              {t('prescription.ofLine')} <bdi dir="ltr">{line.prescription.number}</bdi>
            </p>
          )}
          {line.batch && (
            <p className="text-sm">
              {t('batch.option')} <bdi dir="ltr">{line.batch.number}</bdi> · <bdi dir="ltr">{showExpiry(line.batch.expiryDate)}</bdi> · <bdi>{line.batch.reason}</bdi>
            </p>
          )}
          {line.prescription && excess > 0 && (
            <CheckboxField label={t('prescription.rounding', { count: excess, number: formatNumber(excess, format) })} checked={line.prescription.rounding} disabled={disabled} onChange={(e) => onRounding(e.target.checked)} />
          )}
        </div>
        <div>
          {m.allowSplitPack ? (
            <select aria-label={t('unitOf', { name })} className={control} value={line.unit} disabled={disabled} onChange={(e) => onUnit(e.target.value as Unit)}>
              <option value="Pack">{t('pack')}</option>
              <option value="BaseUnit">{unitName}</option>
            </select>
          ) : (
            <p className="py-2">{t('pack')}</p>
          )}
        </div>
        <div>
          <input
            data-quantity
            aria-label={t('quantityOf', { name })}
            aria-invalid={wrong || undefined}
            aria-describedby={allProblems.length > 0 ? id : undefined}
            dir="ltr"
            inputMode="numeric"
            autoComplete="off"
            maxLength={5}
            disabled={disabled}
            className={`${control} text-center`}
            value={typed ?? String(line.quantity)}
            onFocus={(e) => e.target.select()}
            onChange={(e) => type(e.target.value)}
            onKeyDown={onKeyDown}
            onBlur={() => {
              setTyped(null);
              setWrong(false);
            }}
          />
        </div>
        <div className="col-span-full text-end sm:col-span-1">
          <p className={`font-semibold tabular-nums ${outdated ? 'opacity-60' : ''}`}>
            {parts.length > 0 && <bdi>{formatMoney(parts.reduce((sum, p) => sum + p.totalAmount, 0), format)}</bdi>}
          </p>
          <div className="mt-1 flex justify-end gap-1">
            {onBatch && (
              <Button variant="quiet" className="px-2! py-0.5! text-sm" disabled={disabled} aria-label={t('batch.chooseOf', { name })} onClick={onBatch}>
                {t('batch.choose')}
              </Button>
            )}
            {onDiscount && (
              <Button variant="quiet" className="px-2! py-0.5! text-sm" disabled={disabled} aria-label={t('discountOf', { name })} onClick={onDiscount}>
                {line.discount ? <DiscountText discount={line.discount} /> : t('discount')}
              </Button>
            )}
            <Button variant="quiet" className="px-2! py-0.5! text-sm" disabled={disabled} aria-label={t('removeOf', { name })} onClick={onRemove}>
              {t('remove')}
            </Button>
          </div>
        </div>
      </div>
      {allProblems.length > 0 && (
        <div id={id} role="alert" className="mt-1 text-sm text-danger">
          {allProblems.map((p) => (
            <p key={p}>{/^[A-Z]+\.[A-Z_]+$/.test(p) ? errorText(p) : p}</p>
          ))}
        </div>
      )}
    </li>
  );
}

/** A discount as it was entered: "5%" or an amount. */
export function DiscountText({ discount }: { discount: Discount }) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const value = Number(discount.value);
  return <>{t('discountGiven', { value: discount.type === 'Percent' ? `${formatNumber(value, format)}%` : formatMoney(value, format) })}</>;
}
