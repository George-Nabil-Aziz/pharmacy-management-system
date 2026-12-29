import { useTranslation } from 'react-i18next';
import { formatDate } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { TextField } from '../../ui/Field';

/** First and last business date of an analysis, kept in the address. Empty fields mean the last year. */
export function PeriodFields() {
  const { t } = useTranslation('purchasing');
  const { get, set } = useUrlFilters();
  return (
    <>
      <TextField label={t('from')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
      <TextField label={t('to')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
    </>
  );
}

/** The period that the server used. */
export function PeriodShown({ period }: { period: { from: string; to: string } }) {
  const { t } = useTranslation('purchasing');
  const format = useFormatSettings();
  return <p className="mb-3 text-muted">{t('period', { from: formatDate(period.from, format), to: formatDate(period.to, format) })}</p>;
}
