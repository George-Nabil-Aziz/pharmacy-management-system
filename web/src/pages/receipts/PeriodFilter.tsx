import { useTranslation } from 'react-i18next';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { TextField } from '../../ui/Field';

/** First and last day of the posting, kept in the address. */
export function PeriodFilter() {
  const { t } = useTranslation('receipts');
  const { get, set } = useUrlFilters();
  return (
    <>
      <TextField label={t('postedFrom')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
      <TextField label={t('postedTo')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
    </>
  );
}
