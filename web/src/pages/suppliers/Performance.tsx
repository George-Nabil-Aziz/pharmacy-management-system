import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { PeriodShown } from '../purchasing/Period';
import type { PerformanceList } from '../purchasing/purchasing';
import { SUPPLIERS } from './suppliers';

/** How well the supplier delivered in the last year, in all branches of the user (US-05-23). */
export function Performance({ supplierId }: { supplierId: string }) {
  const { t } = useTranslation('purchasing');
  const format = useFormatSettings();
  const performance = useQuery({ queryKey: [...SUPPLIERS, 'performance', supplierId], queryFn: () => apiFetch<PerformanceList>(`/suppliers/${supplierId}/performance`), staleTime: 0 });
  const percent = (value: number | null) => (value === null ? t('performance.none') : <bdi dir="ltr">{`${formatNumber(value, format)}%`}</bdi>);
  return (
    <Section title={t('performance.section')}>
      <QueryView query={performance}>
        {(list) => (
          <>
            <PeriodShown period={list} />
            <Facts
              items={list.items.flatMap((p) => [
                { label: t('receipts'), value: formatNumber(p.receiptCount, format) },
                { label: t('performance.onTime'), value: percent(p.onTimePercent) },
                { label: t('performance.fillRate'), value: percent(p.fillRatePercent) },
                { label: t('performance.priceVariance'), value: percent(p.priceVariancePercent) },
                { label: t('performance.returnRate'), value: percent(p.returnRatePercent) },
              ])}
            />
          </>
        )}
      </QueryView>
    </Section>
  );
}
