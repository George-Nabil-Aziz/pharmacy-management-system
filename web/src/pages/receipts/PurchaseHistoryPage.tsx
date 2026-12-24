import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { PeriodFilter } from './PeriodFilter';
import { receiptsKey, receiptsPage, showExpiry, type Purchase } from './receipts';

/** What was bought, when, from whom and at what cost: posted receipts only (US-05-08). */
export function PurchaseHistoryPage() {
  const { t } = useTranslation('receipts');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicines = useMedicineChoices();
  const allBranches = useSession((s) => s.me!.allBranches);
  const canSeeAll = useCan('reports.organization.read') || allBranches;
  const { get, set } = useUrlFilters();
  const everywhere = canSeeAll && get('branches') === 'all';
  const filters = Object.fromEntries(['medicineId', 'supplierId', 'from', 'to', 'page'].map((name) => [name, get(name)]));
  const purchases = useQuery({
    queryKey: [...receiptsKey(branchId), 'history', everywhere, filters],
    queryFn: () => apiFetch<Page<Purchase>>(withQuery(everywhere ? '/purchase-history' : `/branches/${branchId}/purchase-history`, filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('history.title')} description={t('history.help')} />
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
        <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />
        {canSeeAll && (
          <SelectField label={t('history.branches')} value={get('branches')} onChange={(e) => set({ branches: e.target.value })}>
            <option value="">{t('history.thisBranch')}</option>
            <option value="all">{t('history.allBranches')}</option>
          </SelectField>
        )}
        <PeriodFilter />
      </div>
      <QueryView query={purchases}>
        {(page) => (
          <>
            <DataTable
              caption={t('history.title')}
              rows={page.items.map((p, i) => ({ ...p, id: `${p.receiptId}-${i}` }))}
              empty={t('history.empty')}
              columns={[
                { header: t('postedOn'), cell: (p) => <bdi>{formatDate(p.businessDate, format)}</bdi> },
                { header: t('medicine'), cell: (p) => <MedicineName medicine={p.medicine} /> },
                { header: t('supplier'), cell: (p) => <bdi>{localName(p.supplier, format.language)}</bdi> },
                {
                  header: t('number'),
                  cell: (p) => (
                    <Link to={`${receiptsPage(p.branchId)}/${p.receiptId}`} className="whitespace-nowrap text-accent underline">
                      <bdi dir="ltr">{p.receiptNumber}</bdi>
                    </Link>
                  ),
                },
                ...(everywhere ? [{ header: t('branch'), cell: (p: Purchase) => <bdi>{p.branchName}</bdi> }] : []),
                { header: t('line.batch'), cell: (p) => <bdi dir="ltr">{p.batchNumber}</bdi> },
                { header: t('line.expiry'), cell: (p) => <bdi dir="ltr">{showExpiry(p.expiryDate)}</bdi> },
                { header: t('line.paid'), numeric: true, cell: (p) => formatNumber(p.paidPacks, format) },
                { header: t('line.bonus'), numeric: true, cell: (p) => formatNumber(p.bonusPacks, format) },
                { header: t('line.cost'), numeric: true, cell: (p) => <bdi>{formatMoney(p.unitCostPerPack, format, 4)}</bdi> },
                { header: t('line.discount'), numeric: true, cell: (p) => formatNumber(p.discountPercent, format) },
                { header: t('line.unitCost'), numeric: true, cell: (p) => <bdi>{formatMoney(p.effectiveUnitCost, format, 4)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
