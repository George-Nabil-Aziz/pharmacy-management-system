import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { DataTable } from '../../ui/DataTable';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { PeriodFields, PeriodShown } from './Period';
import { purchasingKey, type PriceList } from './purchasing';

/** What each supplier took for one medicine, the cheapest unit first (US-05-24). */
export function PricesPage() {
  const { t } = useTranslation('purchasing');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicines = useMedicineChoices(true);
  const { get } = useUrlFilters();
  const medicineId = get('medicineId');
  const filter = { branchId, from: get('from'), to: get('to') };
  const prices = useQuery({
    queryKey: [...purchasingKey(branchId), 'prices', medicineId, filter],
    queryFn: () => apiFetch<PriceList>(withQuery(`/medicines/${medicineId}/supplier-prices`, filter)),
    enabled: medicineId !== '',
    staleTime: 0,
  });
  const money = (value: number | null) => (value === null ? '—' : <bdi>{formatMoney(value, format, 4)}</bdi>);
  return (
    <>
      <PageHeader title={t('prices.title')} description={t('prices.help')} />
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
        <PeriodFields />
      </div>
      {medicineId === '' ? (
        <p className="text-muted">{t('prices.choose')}</p>
      ) : (
        <QueryView query={prices}>
          {(list) => (
            <>
              <PeriodShown period={list} />
              <DataTable
                caption={t('prices.title')}
                rows={list.items.map((i) => ({ ...i.price, supplier: i.supplier, id: i.supplier.id }))}
                empty={t('prices.empty')}
                columns={[
                  { header: t('supplier'), cell: (p) => <bdi>{localName(p.supplier, format.language)}</bdi> },
                  { header: t('prices.unitCost'), numeric: true, cell: (p) => money(p.unitCost) },
                  { header: t('prices.average'), numeric: true, cell: (p) => money(p.averagePackPrice) },
                  { header: t('prices.last'), numeric: true, cell: (p) => money(p.lastPackPrice) },
                  { header: t('prices.lowest'), numeric: true, cell: (p) => money(p.lowestPackPrice) },
                  { header: t('prices.highest'), numeric: true, cell: (p) => money(p.highestPackPrice) },
                  { header: t('prices.bonus'), numeric: true, cell: (p) => (p.bonusRatio === null ? '—' : <bdi dir="ltr">{`${formatNumber(p.bonusRatio * 100, format)}%`}</bdi>) },
                  { header: t('prices.packs'), numeric: true, cell: (p) => t('prices.withBonus', { paid: formatNumber(p.paidPacks, format), bonus: formatNumber(p.bonusPacks, format) }) },
                  { header: t('receipts'), numeric: true, cell: (p) => formatNumber(p.receiptCount, format) },
                ]}
              />
            </>
          )}
        </QueryView>
      )}
    </>
  );
}
