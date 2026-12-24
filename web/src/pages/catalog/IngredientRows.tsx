import { Controller, useFieldArray, type Control, type UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { usePreferences } from '../../stores/preferences';
import { Button } from '../../ui/Button';
import { Combobox } from '../../ui/Combobox';
import { SelectField, TextField } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';
import { referenceChoices, STRENGTH_UNITS } from './catalog';
import type { IngredientValues } from './medicineForm';

type Name = 'ingredients' | `ingredients.${number}.${'ingredient' | 'strengthValue' | 'strengthUnit'}`;

interface Props {
  control: Control<IngredientValues>;
  /** Both from useApiForm. */
  field: (name: Name) => UseFormRegisterReturn & { error?: string };
  errorOf: (name: Name) => string | undefined;
}

/** The active ingredients of a medicine with their strengths (US-03-05). */
export function IngredientRows({ control, field, errorOf }: Props) {
  const { t } = useTranslation('catalog');
  const language = usePreferences((s) => s.language);
  const errorText = useErrorText();
  const { fields, append, remove } = useFieldArray({ control, name: 'ingredients' });
  const error = errorOf('ingredients');
  return (
    <div className="space-y-4">
      {fields.map((row, i) => (
        <fieldset key={row.id} className="grid items-start gap-4 rounded-md border border-line p-4 sm:grid-cols-[3fr_1fr_1fr]">
          <legend className="px-1 text-sm text-muted">{t('ingredientNumber', { number: i + 1 })}</legend>
          <Controller
            control={control}
            name={`ingredients.${i}.ingredient`}
            render={({ field: f }) => (
              <Combobox ref={f.ref} label={t('activeIngredient')} error={errorOf(`ingredients.${i}.ingredient`)} value={f.value} onChange={f.onChange} {...referenceChoices('active-ingredients', language)} />
            )}
          />
          <TextField label={t('strengthValue')} dir="ltr" inputMode="decimal" {...field(`ingredients.${i}.strengthValue`)} />
          <SelectField label={t('strengthUnit')} dir="ltr" {...field(`ingredients.${i}.strengthUnit`)}>
            {STRENGTH_UNITS.map((u) => (
              <option key={u} value={u}>
                {u}
              </option>
            ))}
          </SelectField>
          <div>
            <Button variant="quiet" onClick={() => remove(i)}>
              {t('removeIngredient')}
            </Button>
          </div>
        </fieldset>
      ))}
      {error && (
        <p role="alert" className="text-sm text-danger">
          {errorText(error)}
        </p>
      )}
      <Button variant="secondary" disabled={fields.length >= 10} onClick={() => append({ ingredient: null, strengthValue: '', strengthUnit: 'mg' })}>
        {t('addIngredient')}
      </Button>
    </div>
  );
}
