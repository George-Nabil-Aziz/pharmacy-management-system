import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { decimalText, orNull } from '../../lib/fields';
import { dayIn } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';

const AMOUNT = 'PROCUREMENT.OPENING_BALANCE_INVALID';
const schema = z.object({
  side: z.enum(['byUs', 'toUs']),
  amount: decimalText(2, AMOUNT).refine((v) => Number(v) > 0, AMOUNT),
  asOfDate: z.string().min(1, 'PROCUREMENT.OPENING_BALANCE_DATE_INVALID'),
  reference: z.string(),
});

interface Props {
  supplierId: string;
  branchId: string;
  onSaved: () => void;
  onClose: () => void;
}

/** What was owed before the system was used, once for a supplier in a branch. Who owes it is chosen in words, not with a sign. */
export function OpeningBalanceDialog({ supplierId, branchId, onSaved, onClose }: Props) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const keyFor = useIdempotencyKey();
  const { field, onSubmit, failure, busy } = useApiForm(schema, { side: 'byUs', amount: '', asOfDate: dayIn(format.timeZone), reference: '' }, async ({ side, amount, asOfDate, reference }) => {
    const body = { amount: side === 'toUs' ? `-${amount}` : amount, asOfDate, reference: orNull(reference) };
    await apiFetch(`/branches/${branchId}/suppliers/${supplierId}/opening-balance`, { method: 'POST', body, idempotencyKey: keyFor(body) });
    onSaved();
  });
  return (
    <FormDialog title={t('opening.record')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <p>{t('opening.help')}</p>
      <SelectField label={t('opening.side')} {...field('side')}>
        <option value="byUs">{t('opening.byUs')}</option>
        <option value="toUs">{t('opening.toUs')}</option>
      </SelectField>
      <TextField label={t('amountInput', { currency: format.currency })} dir="ltr" inputMode="decimal" autoComplete="off" {...field('amount')} />
      <TextField label={t('opening.asOf')} type="date" max={dayIn(format.timeZone)} {...field('asOfDate')} />
      <TextField label={t('opening.reference')} hint={t('opening.referenceHint')} dir="auto" autoComplete="off" maxLength={100} {...field('reference')} />
    </FormDialog>
  );
}
