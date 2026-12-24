import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { decimalText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { REASON_CATEGORIES } from './cash';

const NOTE = 'SALES.NOTE_INVALID';
const AMOUNT = 'SALES.AMOUNT_INVALID';
const schema = z.object({
  type: z.enum(['CashIn', 'CashOut']),
  amount: decimalText(2, AMOUNT).refine((v) => v !== '', 'COMMON.REQUIRED').refine((v) => v === '' || (Number(v) > 0 && Number(v) <= 100_000), AMOUNT),
  reasonCategory: z.enum(REASON_CATEGORIES),
  note: z.string().trim().min(5, NOTE).max(250, NOTE),
});

/** Cash added to or taken from a drawer outside a sale (US-06-09). */
export function CashMovementDialog({ path, onSaved, onClose }: { path: string; onSaved: () => void; onClose: () => void }) {
  const { t } = useTranslation('cash');
  const keyFor = useIdempotencyKey();
  const { field, onSubmit, failure, busy } = useApiForm(schema, { type: 'CashIn', amount: '', reasonCategory: 'FloatTopUp', note: '' }, async (body) => {
    await apiFetch(path, { method: 'POST', body, idempotencyKey: keyFor(body) });
    onSaved();
  });
  return (
    <FormDialog title={t('move')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <SelectField label={t('moveType')} {...field('type')}>
        <option value="CashIn">{t('cashIn')}</option>
        <option value="CashOut">{t('cashOut')}</option>
      </SelectField>
      <TextField label={t('amount')} dir="ltr" inputMode="decimal" {...field('amount')} />
      <SelectField label={t('reasonCategory')} {...field('reasonCategory')}>
        {REASON_CATEGORIES.map((c) => (
          <option key={c} value={c}>
            {t(`reasonCategories.${c}`)}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('note')} maxLength={250} {...field('note')} />
    </FormDialog>
  );
}
