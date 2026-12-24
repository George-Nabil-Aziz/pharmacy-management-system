import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { decimalText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import type { Discount } from '../../stores/cart';
import { SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';

const schema = z
  .object({ type: z.enum(['Percent', 'Amount']), value: decimalText(2, 'SALES.DISCOUNT_INVALID'), reason: z.string().max(250, 'COMMON.TOO_LONG') })
  .refine((v) => v.type === 'Amount' || Number(v.value) <= 100, { path: ['value'], message: 'SALES.DISCOUNT_INVALID' });

interface Props {
  title: string;
  discount: Discount | null;
  /** One reason belongs to the whole sale. */
  reason: string;
  notice: ReactNode;
  onSave: (discount: Discount | null, reason: string) => void;
  onClose: () => void;
}

/** A discount of a line or of the whole sale; an empty value removes it (US-06-06). */
export function DiscountDialog({ title, discount, reason, notice, onSave, onClose }: Props) {
  const { t } = useTranslation('pos');
  const { field, onSubmit, failure, busy } = useApiForm(schema, { type: discount?.type ?? 'Percent', value: discount?.value ?? '', reason }, async (v) => {
    onSave(Number(v.value) > 0 ? { type: v.type, value: v.value } : null, v.reason.trim());
    onClose();
  });
  return (
    <FormDialog title={title} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('applyDiscount')}>
      {notice}
      <SelectField label={t('discountType')} {...field('type')}>
        <option value="Percent">{t('percent')}</option>
        <option value="Amount">{t('amountOfMoney')}</option>
      </SelectField>
      <TextField label={t('discountValue')} hint={t('discountHint')} dir="ltr" inputMode="decimal" autoComplete="off" data-autofocus {...field('value')} />
      <TextField label={t('discountReason')} dir="auto" autoComplete="off" maxLength={250} {...field('reason')} />
    </FormDialog>
  );
}
