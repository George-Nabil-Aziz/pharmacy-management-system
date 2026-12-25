import { useTranslation } from 'react-i18next';
import { dayIn } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { SelectField, TextField } from '../../ui/Field';
import { PRESETS } from './reports';
import { CUSTOM, DEFAULT_PRESET } from './usePeriod';

export function PeriodFilter({ shown }: { /** The dates of the report on the page: own dates start with them. */ shown?: { from?: string; to?: string } }) {
  const { t } = useTranslation('reports');
  const { timeZone } = useFormatSettings();
  const { get, set } = useUrlFilters();
  const choose = (preset: string) => set(preset === CUSTOM ? { preset, from: shown?.from ?? '', to: shown?.to ?? '' } : { preset: preset === DEFAULT_PRESET ? '' : preset, from: '', to: '' });
  return (
    <>
      <SelectField label={t('periodLabel')} value={get('preset') || DEFAULT_PRESET} onChange={(e) => choose(e.target.value)}>
        {[...PRESETS, CUSTOM].map((p) => (
          <option key={p} value={p}>
            {t(`presets.${p}`)}
          </option>
        ))}
      </SelectField>
      {get('preset') === CUSTOM && (
        <>
          <TextField label={t('from')} type="date" max={get('to') || dayIn(timeZone)} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
          <TextField label={t('to')} type="date" min={get('from')} max={dayIn(timeZone)} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
        </>
      )}
    </>
  );
}
