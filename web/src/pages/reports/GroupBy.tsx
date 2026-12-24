import { useTranslation } from 'react-i18next';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { SelectField } from '../../ui/Field';

/** What one row of a report is; the first choice is the usual one. Another grouping has other columns, so the order starts again. */
export function GroupBy({ options }: { options: readonly string[] }) {
  const { t } = useTranslation('reports');
  const { get, set } = useUrlFilters();
  return (
    <SelectField label={t('groupBy')} value={get('groupBy') || options[0]} onChange={(e) => set({ groupBy: e.target.value === options[0] ? '' : e.target.value, sort: '' })}>
      {options.map((o) => (
        <option key={o} value={o}>
          {t(`groups.${o}`)}
        </option>
      ))}
    </SelectField>
  );
}
