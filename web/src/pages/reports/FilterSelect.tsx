import { useTranslation } from 'react-i18next';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { SelectField } from '../../ui/Field';

/** A filter of a report with a few values; the first choice is all of them. */
export function FilterSelect({ name, label, values, text }: { name: string; label: string; values: readonly string[]; text: (value: string) => string }) {
  const { t } = useTranslation();
  const { get, set } = useUrlFilters();
  return (
    <SelectField label={label} value={get(name)} onChange={(e) => set({ [name]: e.target.value })}>
      <option value="">{t('all')}</option>
      {values.map((v) => (
        <option key={v} value={v}>
          {text(v)}
        </option>
      ))}
    </SelectField>
  );
}
