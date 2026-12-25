import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Column, type Page } from '../../ui/DataTable';
import { SearchField, SelectField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { categoryPaths, useCategories } from '../catalog/catalog';
import { FlagFilter } from './FlagFilter';
import { stockKey, stockPath, useStockCardLink, type MedicineStock } from './stock';

const FLAGS = ['lowStock', 'nearExpiry', 'expired', 'quarantined', 'includeZero'] as const;
const QUANTITIES = ['onHand', 'reserved', 'sellable', 'nearExpiry', 'expired', 'quarantined'] as const;

type Row = MedicineStock & { id: string };

/** What the branch has of every medicine (US-04-07). */
export function StockPage() {
  const { t } = useTranslation('stock');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canSeeReports = useCan('reports.inventory.read');
  const canSeeCategories = useCan('catalog.medicines.read');
  const linkOf = useStockCardLink(branchId);
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(['search', 'categoryId', ...FLAGS, 'sort', 'page'].map((name) => [name, get(name)]));
  const stock = useQuery({
    queryKey: [...stockKey(branchId), 'overview', filters],
    queryFn: () => apiFetch<Page<MedicineStock>>(withQuery(`${stockPath(branchId)}/stock`, filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const columns = (withValue: boolean): Column<Row>[] => [
    { header: t('medicine'), sort: 'name', cell: (r) => <MedicineName medicine={r.medicine} to={linkOf(r.id)} /> },
    ...QUANTITIES.map((name): Column<Row> => ({ header: t(name), sort: name === 'sellable' ? name : undefined, numeric: true, cell: (r) => formatNumber(r[name], format) })),
    { header: t('earliestExpiry'), sort: 'earliestSellableExpiry', cell: (r) => r.earliestSellableExpiry && <bdi>{formatDate(r.earliestSellableExpiry, format)}</bdi> },
    {
      header: t('reorder.min'),
      cell: (r) => (
        <>
          {r.reorderMin !== null && formatNumber(r.reorderMin, format)} {r.isLow && <Badge tone="warning">{t('isLow')}</Badge>}
        </>
      ),
    },
    ...(withValue ? [{ header: t('value'), sort: 'onHandValue', numeric: true, cell: (r: Row) => r.onHandValue !== undefined && <bdi>{formatMoney(r.onHandValue, format)}</bdi> }] : []),
  ];
  return (
    <>
      <PageHeader title={t('overview.title')} description={t('overview.help')}>
        {canSeeReports && (
          <>
            <ButtonLink to={`/b/${branchId}/reports/stock`} variant="secondary">
              {t('overview.valueReport')}
            </ButtonLink>
            <ButtonLink to={`/b/${branchId}/reports/expiry`} variant="secondary">
              {t('overview.expiryReport')}
            </ButtonLink>
          </>
        )}
      </PageHeader>
      <div role="search" className="mb-4 space-y-4">
        <div className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
          <SearchField label={t('search')} value={get('search')} onSearch={(search) => set({ search })} />
          {canSeeCategories && <CategoryFilter />}
        </div>
        <div className="flex flex-wrap gap-x-6 gap-y-2">
          {FLAGS.map((name) => (
            <FlagFilter key={name} name={name} label={t(`filters.${name}`)} />
          ))}
        </div>
      </div>
      <QueryView query={stock}>
        {(page) => (
          <>
            <DataTable
              caption={t('overview.title')}
              rows={page.items.map((r) => ({ ...r, id: r.medicine.id }))}
              empty={t('overview.empty')}
              columns={columns(page.items.some((r) => r.onHandValue !== undefined))}
              sort={get('sort') || 'name'}
              onSort={(sort) => set({ sort })}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}

function CategoryFilter() {
  const { t } = useTranslation('stock');
  const { language } = useFormatSettings();
  const { get, set } = useUrlFilters();
  const categories = useCategories();
  return (
    <SelectField label={t('category')} value={get('categoryId')} onChange={(e) => set({ categoryId: e.target.value })}>
      <option value="">{t('common:all')}</option>
      {[...categoryPaths(categories.data ?? [], language)].map(([id, name]) => (
        <option key={id} value={id}>
          {name}
        </option>
      ))}
    </SelectField>
  );
}
