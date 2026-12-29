import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { CartLine, PickedBatch } from '../../stores/cart';
import { Button } from '../../ui/Button';
import type { Page } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { TextField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { showExpiry } from '../receipts/receipts';
import { BatchState } from '../stock/BatchState';
import type { Batch } from '../stock/stock';
import { posKey, useStockText } from './pos';

interface Props {
  branchId: string;
  line: CartLine;
  notice: ReactNode;
  /** Undefined: back to the batch that expires first. */
  onPick: (batch: PickedBatch | undefined) => void;
  onClose: () => void;
}

/** Sells the box that the customer holds instead of the first to expire (US-06-15). The server checks batch, permission and reason again. */
export function BatchDialog({ branchId, line, notice, onPick, onClose }: Props) {
  const { t } = useTranslation(['pos', 'stock']);
  const format = useFormatSettings();
  const stockText = useStockText();
  const name = useMedicineNames()(line.medicine).primary;
  const [chosen, setChosen] = useState(line.batch?.id ?? '');
  const [reason, setReason] = useState(line.batch?.reason ?? '');
  const [tried, setTried] = useState(false);
  const batches = useQuery({
    queryKey: [...posKey(branchId), 'batches', line.medicine.id],
    queryFn: async () => (await apiFetch<Page<Batch>>(withQuery(`/branches/${branchId}/inventory/batches`, { medicineId: line.medicine.id, onlyWithStock: 'true', pageSize: 100 }))).items,
    staleTime: 0,
    gcTime: 0,
  });
  const first = batches.data?.find((b) => b.ineligibleReason === null && b.sellable > 0);
  const clean = reason.trim();
  const save = () => {
    setTried(true);
    const batch = batches.data?.find((b) => b.id === chosen);
    if (batch && clean.length >= 5) onPick({ id: batch.id, number: batch.batchNumber, expiryDate: batch.expiryDate, available: batch.sellable, reason: clean });
  };
  return (
    <Dialog title={`${t('batch.title')}: ${name}`} onClose={onClose}>
      <form
        noValidate
        onSubmit={(e) => {
          e.preventDefault();
          save();
        }}
      >
        <div className="space-y-4">
          {notice}
          <p>{t('batch.help')}</p>
          <QueryView query={batches}>
            {(found) =>
              found.length === 0 ? (
                <p>{t('batch.none')}</p>
              ) : (
                <fieldset className="space-y-2">
                  <legend className="mb-1 font-medium">{t('batch.option')}</legend>
                  {found.map((b) => (
                    <label key={b.id} className="flex items-start gap-3 rounded-md border border-line p-3">
                      <input type="radio" name="batch" className="mt-1 size-4 accent-accent" disabled={b.ineligibleReason !== null || b.sellable <= 0} checked={chosen === b.id} onChange={() => setChosen(b.id)} />
                      <span>
                        <bdi dir="ltr" className="font-semibold">
                          {b.batchNumber}
                        </bdi>{' '}
                        · <bdi dir="ltr">{showExpiry(b.expiryDate)}</bdi> · {stockText({ sellableQuantity: b.sellable, packSize: line.medicine.packSize })}
                        {b.sellingPriceOverride !== null && (
                          <>
                            {' '}
                            · <bdi>{formatMoney(b.sellingPriceOverride, format, 4)}</bdi>
                          </>
                        )}
                        {b.id === first?.id && <> · {t('batch.first')}</>} {b.ineligibleReason !== null && <BatchState batch={b} />}
                      </span>
                    </label>
                  ))}
                </fieldset>
              )
            }
          </QueryView>
          <TextField label={t('batch.reason')} hint={t('batch.reasonHint')} error={tried && clean.length < 5 ? 'SALES.NOTE_INVALID' : undefined} dir="auto" autoComplete="off" maxLength={250} value={reason} onChange={(e) => setReason(e.target.value)} />
        </div>
        <DialogActions>
          <Button variant="secondary" onClick={onClose}>
            {t('common:cancel')}
          </Button>
          {line.batch && (
            <Button variant="secondary" onClick={() => onPick(undefined)}>
              {t('batch.automatic')}
            </Button>
          )}
          <Button type="submit" disabled={chosen === ''}>
            {t('batch.save')}
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
