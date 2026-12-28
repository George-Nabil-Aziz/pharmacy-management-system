import { useQuery } from '@tanstack/react-query';
import type { UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import { SelectField, TextField } from '../../ui/Field';
import { showExpiry } from '../receipts/receipts';
import { returnsKey, returnsPath, type EligibleBatch, type LineValues, type ReturnLine } from './supplierReturns';

interface Props {
  branchId: string;
  supplierId: string | undefined;
  /** The saved draft: what it holds is available for this line. */
  returnId: string | undefined;
  index: number;
  line: LineValues;
  quantity: UseFormRegisterReturn & { error?: string };
  batch: UseFormRegisterReturn & { error?: string };
  /** The user may take another batch than the first to expire. */
  canChoose: boolean;
  /** What the server holds for this line; missing while something is not saved. */
  held: ReturnLine[] | undefined;
  onRemove: () => void;
}

/** One medicine that goes back, with the batches of the supplier that are there. */
export function ReturnLineRow({ branchId, supplierId, returnId, index, line, quantity, batch, canChoose, held, onRemove }: Props) {
  const { t } = useTranslation(['supplierReturns', 'stock']);
  const format = useFormatSettings();
  const filter = { supplierId, medicineId: line.medicineId, returnId };
  const eligible = useQuery({
    queryKey: [...returnsKey(branchId), 'eligible', filter],
    queryFn: () => apiFetch<{ items: EligibleBatch[] }>(withQuery(`${returnsPath(branchId)}/eligible-batches`, filter)),
    enabled: supplierId !== undefined,
    staleTime: 0,
  });
  const batches = eligible.data?.items ?? [];
  const nameOf = (b: EligibleBatch) =>
    [b.batchNumber, showExpiry(b.expiryDate), b.state && t(`stock:states.${b.state}`), t('line.available', { units: formatNumber(b.available, format) })].filter(Boolean).join(' · ');
  const total = batches.reduce((sum, b) => sum + b.available, 0);
  const chosen = batches.find((b) => b.batchId === line.batchId);
  return (
    <li className="border-b border-line px-3 py-3 last:border-b-0">
      <div role="group" aria-label={t('line.of', { number: index + 1, name: line.medicineName })} className="grid items-start gap-3 sm:grid-cols-[1fr_10rem] lg:grid-cols-[1.2fr_9rem_1.5fr_auto]">
        <div className="min-w-0 lg:pt-8">
          <span className="text-sm text-muted">{formatNumber(index + 1, format)}.</span> <bdi>{line.medicineName}</bdi>
          {batches[0] && <span className="block text-sm text-muted">{t('line.packSize', { units: formatNumber(batches[0].medicine.packSize, format) })}</span>}
        </div>
        <TextField label={t('units')} dir="ltr" inputMode="numeric" autoComplete="off" maxLength={7} {...quantity} />
        <div className="min-w-0 space-y-1 max-lg:col-span-full">
          {canChoose ? (
            <SelectField label={t('batch')} {...batch}>
              <option value="">{t('line.first')}</option>
              {/* Until the batches are there, the saved choice must stay the value of the list. */}
              {line.batchId && !chosen && <option value={line.batchId}>{held?.find((h) => h.batchId === line.batchId)?.batchNumber ?? t('chosen')}</option>}
              {batches.map((b) => (
                <option key={b.batchId} value={b.batchId}>
                  {nameOf(b)}
                </option>
              ))}
            </SelectField>
          ) : (
            <>
              <p className="font-medium">{t(line.batchId ? 'chosen' : 'line.first')}</p>
              <ul className="text-sm">
                {(chosen ? [chosen] : batches).map((b) => (
                  <li key={b.batchId}>
                    <bdi>{nameOf(b)}</bdi>
                  </li>
                ))}
              </ul>
            </>
          )}
          {eligible.isError && <p className="text-sm text-danger">{t('common:listFailed')}</p>}
          {eligible.data && (
            <p className={`text-sm ${total === 0 ? 'text-danger' : 'text-muted'}`}>{total === 0 ? t('line.none') : t('line.total', { units: formatNumber(total, format) })}</p>
          )}
          {held && held.length > 0 && (
            <p className="text-sm">
              {t('line.held')} <bdi>{held.map((h) => `${h.batchNumber}: ${formatNumber(h.quantity, format)}`).join(format.language === 'ar' ? '، ' : ', ')}</bdi>
            </p>
          )}
        </div>
        <Button variant="quiet" className="max-lg:justify-self-start lg:mt-7" aria-label={t('line.removeOf', { name: line.medicineName })} onClick={onRemove}>
          {t('line.remove')}
        </Button>
      </div>
    </li>
  );
}
