import { Controller, useWatch, type Control, type UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Combobox } from '../../ui/Combobox';
import { SelectField, TextField } from '../../ui/Field';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import type { ItemsForm, ItemValues } from './prescriptionForm';
import { ROUTES, UNITS } from './prescriptions';

export type ItemName = 'items' | `items.${number}.${keyof ItemValues}`;

export interface ItemFieldsProps {
  control: Control<ItemsForm>;
  /** Both from useApiForm. */
  field: (name: ItemName) => UseFormRegisterReturn & { error?: string };
  errorOf: (name: ItemName) => string | undefined;
}

/** The fields of the item in row `index` (US-08-04). */
export function ItemFields({ control, field, errorOf, index }: ItemFieldsProps & { index: number }) {
  const { t } = useTranslation('prescriptions');
  const medicines = useMedicineChoices();
  const row = `items.${index}` as const;
  const kind = useWatch({ control, name: `${row}.kind` });
  return (
    <div className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
      <SelectField label={t('item.kind')} {...field(`${row}.kind`)}>
        <option value="medicine">{t('item.kinds.medicine')}</option>
        <option value="text">{t('item.kinds.text')}</option>
      </SelectField>
      <div className="lg:col-span-3">
        {kind === 'medicine' ? (
          <Controller
            control={control}
            name={`${row}.medicine`}
            render={({ field: f }) => <Combobox ref={f.ref} label={t('item.medicine')} hint={t('item.medicineHint')} error={errorOf(`${row}.medicine`)} value={f.value} onChange={f.onChange} {...medicines} />}
          />
        ) : (
          <TextField label={t('item.freeText')} hint={t('item.freeTextHint')} dir="auto" autoComplete="off" maxLength={200} {...field(`${row}.freeTextMedicineName`)} />
        )}
      </div>
      <TextField label={t('item.quantity')} dir="ltr" inputMode="numeric" autoComplete="off" maxLength={4} {...field(`${row}.prescribedQuantity`)} />
      <SelectField label={t('item.unit')} {...field(`${row}.prescribedUnit`)}>
        {UNITS.map((u) => (
          <option key={u} value={u}>
            {t(`units.${u}`)}
          </option>
        ))}
      </SelectField>
      <TextField label={t('item.dosage')} hint={t('item.dosageHint')} dir="auto" autoComplete="off" maxLength={100} {...field(`${row}.dosage`)} />
      <TextField label={t('item.frequency')} hint={t('item.frequencyHint')} dir="auto" autoComplete="off" maxLength={100} {...field(`${row}.frequency`)} />
      <TextField label={t('item.durationDays')} dir="ltr" inputMode="numeric" autoComplete="off" maxLength={3} {...field(`${row}.durationDays`)} />
      <SelectField label={t('item.route')} {...field(`${row}.route`)}>
        <option value="">{t('notRecorded')}</option>
        {ROUTES.map((r) => (
          <option key={r} value={r}>
            {t(`routes.${r}`)}
          </option>
        ))}
      </SelectField>
      <div className="sm:col-span-2">
        <TextField label={t('item.instructions')} hint={t('item.instructionsHint')} dir="auto" autoComplete="off" maxLength={500} {...field(`${row}.instructions`)} />
      </div>
    </div>
  );
}
