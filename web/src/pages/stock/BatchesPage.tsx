import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { BatchState } from './BatchState';
import { FlagFilter } from './FlagFilter';
import { BATCH_STATUSES, stockKey, stockPage, stockPath, useStockCardLink, type Batch } from './stock';

const FILTERS = ['medicineId', 'status', 'expiryFrom', 'expiryTo', 'batchNumber', 'supplierId', 'page'];

/** The batches of the branch, the first to expire first (US-04-01). */
export function BatchesPage() {
  const { t } = useTranslation('stock');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const [canSeeMedicines, canSeeSuppliers] = [useCan('catalog.medicines.read'), useCan('procurement.suppliers.read')];
  const medicines = useMedicineChoices();
  const linkOf = useStockCardLink(branchId);
  const { get, set } = useUrlFilters();
  // Batches are never deleted, so the empty ones would soon hide the others.
  const onlyWithStock = get('withEmpty') !== 'true' && get('status') !== 'Depleted';
  const filters = { ...Object.fromEntries(FILTERS.map((name) => [name, get(name)])), onlyWithStock: String(onlyWithStock) };
  const batches = useQuery({
    queryKey: [...stockKey(branchId), 'batches', filters],
    queryFn: () => apiFetch<Page<Batch>>(withQuery(`${stockPath(branchId)}/batches`, filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('batches.title')} description={t('batches.help')} />
      <div role="search" className="mb-4 space-y-4">
        <div className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
          <SearchField label={t('batches.searchNumber')} value={get('batchNumber')} onSearch={(batchNumber) => set({ batchNumber })} />
          {canSeeMedicines && <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />}
          {canSeeSuppliers && <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />}
          <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {BATCH_STATUSES.map((s) => (
              <option key={s} value={s}>
                {t(`states.${s}`)}
              </option>
            ))}
          </SelectField>
          <TextField label={t('batches.expiryFrom')} type="date" max={get('expiryTo')} value={get('expiryFrom')} onChange={(e) => set({ expiryFrom: e.target.value })} />
          <TextField label={t('batches.expiryTo')} type="date" min={get('expiryFrom')} value={get('expiryTo')} onChange={(e) => set({ expiryTo: e.target.value })} />
        </div>
        <FlagFilter name="withEmpty" label={t('batches.withEmpty')} />
      </div>
      <QueryView query={batches}>
        {(page) => (
          <>
            <DataTable
              caption={t('batches.title')}
              rows={page.items}
              empty={t('batches.empty')}
              columns={[
                {
                  header: t('batch'),
                  cell: (b) => (
                    <Link to={`${stockPage(branchId)}/batches/${b.id}`} className="text-accent underline">
                      <bdi dir="ltr">{b.batchNumber}</bdi>
                    </Link>
                  ),
                },
                { header: t('medicine'), cell: (b) => <MedicineName medicine={b.medicine} to={linkOf(b.medicine.id)} /> },
                { header: t('expiryDate'), cell: (b) => <bdi>{formatDate(b.expiryDate, format)}</bdi> },
                { header: t('common:status'), cell: (b) => <BatchState batch={b} /> },
                { header: t('onHand'), numeric: true, cell: (b) => formatNumber(b.onHand, format) },
                { header: t('reserved'), numeric: true, cell: (b) => formatNumber(b.reserved, format) },
                { header: t('sellable'), numeric: true, cell: (b) => formatNumber(b.sellable, format) },
                ...(page.items.some((b) => b.unitCost !== undefined)
                  ? [
                      { header: t('unitCost'), numeric: true, cell: (b: Batch) => b.unitCost !== undefined && <bdi>{formatMoney(b.unitCost, format, 4)}</bdi> },
                      { header: t('value'), numeric: true, cell: (b: Batch) => b.onHandValue !== undefined && <bdi>{formatMoney(b.onHandValue, format)}</bdi> },
                    ]
                  : []),
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
