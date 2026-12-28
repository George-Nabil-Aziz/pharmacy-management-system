import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { asText, decimalText, orNull, requiredText, wholeText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { Combobox } from '../../ui/Combobox';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { readExpiry } from '../receipts/receipts';
import { REASON } from '../stock/stock';
import { EXCLUSIONS, MAX_UNITS, stocktakesPath, type StocktakeLine } from './stocktakes';

interface Props {
  branchId: string;
  stocktakeId: string;
  onSaved: () => unknown;
  onClose: () => void;
}

const excludeSchema = z
  .object({ excludeReason: z.string().min(1, 'COMMON.REQUIRED'), excludeNote: z.string().trim().max(500, 'COMMON.MAX_LENGTH') })
  .refine((v) => v.excludeReason !== 'Other' || v.excludeNote.length >= REASON.min, { path: ['excludeNote'], message: REASON.code });

/** Leaves a line out of the count; its stock stays as it is (US-04-24-AC5). */
export function ExcludeDialog({ branchId, stocktakeId, line, name, onSaved, onClose }: Props & { line: StocktakeLine; name: string }) {
  const { t } = useTranslation('stocktakes');
  const { field, onSubmit, failure, busy } = useApiForm(excludeSchema, { excludeReason: line.excludeReason ?? '', excludeNote: line.excludeNote ?? '' }, async ({ excludeReason, excludeNote }) => {
    await apiFetch(`${stocktakesPath(branchId)}/${stocktakeId}/lines/${line.id}`, { method: 'PUT', body: { excludeReason, excludeNote: orNull(excludeNote) } });
    await onSaved();
    onClose();
  });
  return (
    <FormDialog title={t('exclude.title', { name })} submitLabel={t('exclude.confirm')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <p>{t('exclude.help')}</p>
      <SelectField label={t('exclude.reason')} {...field('excludeReason')}>
        <option value="">{t('common:choose')}</option>
        {EXCLUSIONS.map((r) => (
          <option key={r} value={r}>
            {t(`exclusions.${r}`)}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('note')} hint={t('exclude.noteHint')} maxLength={500} {...field('excludeNote')} />
    </FormDialog>
  );
}

const COUNT = 'INVENTORY.INVALID_QUANTITY';
const COST = 'INVENTORY.UNIT_COST_INVALID';
const foundSchema = z.object({
  medicine: z
    .object({ id: z.string(), label: z.string() })
    .nullable()
    .refine((v): boolean => v !== null, 'COMMON.REQUIRED'),
  batchNumber: requiredText,
  expiry: z.string().refine((v) => readExpiry(v) !== null, 'INVENTORY.EXPIRY_DATE_INVALID'),
  countedQuantity: wholeText(0, MAX_UNITS, COUNT).refine((v) => v !== '', COUNT),
  unitCost: decimalText(4, COST),
});

/** Adds a batch that is on the shelf and not in the list (US-04-24-AC4). Only approvers type a cost. */
export function FoundDialog({ branchId, stocktakeId, withCost, onSaved, onClose }: Props & { withCost: boolean }) {
  const { t } = useTranslation('stocktakes');
  const choices = useMedicineChoices(true);
  const { field, form, errorOf, onSubmit, failure, busy } = useApiForm(
    foundSchema,
    { medicine: null, batchNumber: '', expiry: '', countedQuantity: '', unitCost: '' },
    async (v) => {
      await apiFetch(`${stocktakesPath(branchId)}/${stocktakeId}/lines`, {
        method: 'POST',
        body: { medicineId: v.medicine!.id, batchNumber: v.batchNumber, expiry: readExpiry(v.expiry), countedQuantity: Number(v.countedQuantity), unitCost: orNull(v.unitCost) },
      });
      await onSaved();
      onClose();
    },
    { medicineId: 'medicine', expiryDate: 'expiry' },
  );
  return (
    <FormDialog title={t('found.title')} submitLabel={t('found.confirm')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <p>{t('found.help')}</p>
      <Combobox
        label={t('medicine')}
        hint={t('medicineHint')}
        error={errorOf('medicine')}
        {...choices}
        value={form.watch('medicine')}
        onChange={(m) => form.setValue('medicine', m, { shouldValidate: form.formState.isSubmitted })}
      />
      <TextField label={t('batch')} dir="ltr" maxLength={40} {...field('batchNumber')} />
      <TextField label={t('expiry')} hint={t('found.expiryHint')} dir="ltr" {...field('expiry')} />
      <TextField label={t('units')} inputMode="numeric" dir="ltr" maxLength={9} {...field('countedQuantity')} />
      {withCost && <TextField label={t('unitCost')} hint={t('found.costHint')} inputMode="decimal" dir="ltr" {...field('unitCost')} />}
    </FormDialog>
  );
}

const costSchema = z.object({ unitCost: decimalText(4, COST).refine((v) => v !== '', COST) });

/** What one unit of a found batch is worth; without it the batch cannot enter the stock. */
export function CostDialog({ branchId, stocktakeId, line, name, onSaved, onClose }: Props & { line: StocktakeLine; name: string }) {
  const { t } = useTranslation('stocktakes');
  const { field, onSubmit, failure, busy } = useApiForm(costSchema, { unitCost: asText(line.unitCost) }, async (values) => {
    await apiFetch(`${stocktakesPath(branchId)}/${stocktakeId}/lines/${line.id}/unit-cost`, { method: 'PUT', body: values });
    await onSaved();
    onClose();
  });
  return (
    <FormDialog title={t('cost.title', { name })} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <p>{t('cost.help')}</p>
      <TextField label={t('unitCost')} inputMode="decimal" dir="ltr" {...field('unitCost')} />
    </FormDialog>
  );
}
