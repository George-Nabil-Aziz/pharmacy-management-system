import { useQuery } from '@tanstack/react-query';
import { useWatch, type Control, type Path } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatMoney, formatNumber } from '../../lib/format';
import type { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import { SelectField, TextField } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';
import { MEDICINES, type Medicine } from '../catalog/catalog';
import { isNewBatch, type DocumentValues, type LineValues } from './documentForm';
import { batchName, COSTS, PRICES, REASON, REASONS, useBatch, type Kind } from './documents';
import { TargetPrice } from './TargetPrice';

interface Props {
  kind: Kind;
  branchId: string;
  index: number;
  line: LineValues;
  control: Control<DocumentValues>;
  field: ReturnType<typeof useApiForm<DocumentValues>>['field'];
  onRemove: () => void;
}

/** One line of a draft. A new batch is described, a known one is only named. */
export function LineRow({ kind, branchId, index, line, control, field: fieldOf, onRemove }: Props) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const seesCosts = useCan(COSTS);
  const setsPrices = useCan(PRICES);
  const action = useWatch({ control, name: `lines.${index}.action` });
  const field = (name: keyof LineValues) => fieldOf(`lines.${index}.${name}` as Path<DocumentValues>);
  const isNew = isNewBatch(line);
  const isOpening = kind === 'openingBalances';
  const reclassified = !isNew && action === 'Reclassify';
  const source = useBatch(branchId, line.batchId || null, line.batchName === '');
  const saved = line.packSize > 0;
  const chosen = useQuery({ queryKey: [...MEDICINES, line.medicineId, 'pack'], queryFn: () => apiFetch<Medicine>(`/catalog/medicines/${line.medicineId}`), enabled: isOpening && !saved }).data;
  const packSize = saved ? line.packSize : chosen?.packSize;
  const batch = line.batchName || (source && batchName(source));
  const refused = field('medicineId').error ?? field('batchId').error;
  const costHint = isOpening ? (seesCosts ? undefined : 'line.costHidden') : seesCosts ? 'line.costOptional' : 'line.costHiddenOptional';
  return (
    <li className="border-b border-line p-4 last:border-b-0">
      <div role="group" aria-label={t('line.of', { number: index + 1, name: [line.medicineName, batch].filter(Boolean).join(' · ') })} className="space-y-3">
        <div className="flex flex-wrap items-start justify-between gap-2">
          <div>
            <span className="text-sm text-muted">{formatNumber(index + 1, format)}.</span> <bdi className="font-medium">{line.medicineName}</bdi>{' '}
            {isNew ? !isOpening && <span className="text-sm text-muted">{t('line.found')}</span> : <bdi dir="ltr">{batch}</bdi>}
            <span className="block text-sm text-muted empty:hidden">
              {isOpening && packSize !== undefined && t('line.packSize', { units: formatNumber(packSize, format) })}
              {line.onHand !== null && t('onHand', { units: formatNumber(line.onHand, format) })}
            </span>
            {refused && (
              <p role="alert" className="text-sm text-danger">
                {errorText(refused)}
              </p>
            )}
          </div>
          <Button variant="quiet" className="px-2! py-0.5! text-sm" aria-label={t('line.removeOf', { name: line.medicineName })} onClick={onRemove}>
            {t('line.remove')}
          </Button>
        </div>
        <div className="grid grid-cols-2 items-start gap-3 sm:grid-cols-3 lg:grid-cols-6">
          {kind === 'adjustments' && !isNew && (
            <div className="col-span-full sm:col-span-1 lg:col-span-2">
              <SelectField label={t('line.action')} {...field('action')}>
                <option value="">{t('common:choose')}</option>
                {(['Decrease', 'Increase', 'Reclassify'] as const).map((a) => (
                  <option key={a} value={a}>
                    {t(`actions.${a}`)}
                  </option>
                ))}
              </SelectField>
            </div>
          )}
          {(isNew || reclassified) && (
            <>
              <TextField label={t(reclassified ? 'line.rightBatch' : 'line.batch')} dir="ltr" autoComplete="off" autoCapitalize="characters" maxLength={40} {...field('batchNumber')} />
              <TextField label={t(reclassified ? 'line.rightExpiry' : 'line.expiry')} dir="ltr" autoComplete="off" inputMode="numeric" placeholder={t('line.expiryFormat')} maxLength={10} {...field('expiryDate')} />
            </>
          )}
          {isOpening && <TextField label={t('line.packs')} dir="ltr" autoComplete="off" inputMode="numeric" maxLength={7} {...field('packs')} />}
          <TextField label={t(isOpening ? 'line.looseUnits' : 'line.units')} dir="ltr" autoComplete="off" inputMode="numeric" maxLength={7} {...field('units')} />
          {isNew && (
            <>
              <TextField label={t('line.cost')} hint={costHint && t(costHint)} dir="ltr" autoComplete="off" inputMode="decimal" maxLength={13} {...field('unitCost')} />
              {isOpening || setsPrices ? (
                <TextField label={t('line.price')} hint={t('line.priceHint')} dir="ltr" autoComplete="off" inputMode="decimal" maxLength={13} {...field('price')} />
              ) : (
                line.price !== '' && <EnteredPrice price={line.price} error={field('price').error} />
              )}
            </>
          )}
          {kind === 'adjustments' && !reclassified && (
            <SelectField label={t('common:reason')} {...field('reason')}>
              <option value="">{t('common:choose')}</option>
              {REASONS.map((r) => (
                <option key={r} value={r}>
                  {t(`reasons.${r}`)}
                </option>
              ))}
            </SelectField>
          )}
          {!isOpening && (
            <div className="col-span-full lg:col-span-2">
              <TextField label={t('line.note')} dir="auto" autoComplete="off" maxLength={REASON.max} {...field('note')} />
            </div>
          )}
          {reclassified && <TargetPrice branchId={branchId} index={index} batchId={line.batchId} control={control} />}
        </div>
      </div>
    </li>
  );
}

/** A price that somebody else entered, for a user who may not change prices. It stays as long as the batch does. */
function EnteredPrice({ price, error }: { price: string; error?: string }) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const errorText = useErrorText();
  return (
    <div>
      <p className="mb-1 font-medium">{t('line.price')}</p>
      <p className="py-2">
        <bdi>{formatMoney(Number(price), format, 4)}</bdi>
      </p>
      {error ? (
        <p role="alert" className="mt-1 text-sm text-danger">
          {errorText(error)}
        </p>
      ) : (
        <p className="mt-1 text-sm text-muted">{t('line.priceEntered')}</p>
      )}
    </div>
  );
}
