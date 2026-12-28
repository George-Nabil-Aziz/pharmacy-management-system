import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { ordersKey, ordersPage, ordersPath, STATUSES, type OrderListItem } from './orders';
import { OrderStatus } from './OrderStatus';

const FILTERS = ['status', 'supplierId', 'number', 'medicineId', 'page'];

/** The purchase orders of a branch, newest first (US-05-09). */
export function OrdersPage() {
  const { t } = useTranslation('purchaseOrders');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canCreate = useCan('procurement.purchase-orders.create');
  const medicines = useMedicineChoices();
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const orders = useQuery({
    queryKey: [...ordersKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<OrderListItem>>(withQuery(ordersPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')}>{canCreate && <ButtonLink to={`${ordersPage(branchId)}/new`}>{t('new')}</ButtonLink>}</PageHeader>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SearchField label={t('searchNumber')} value={get('number')} onSearch={(number) => set({ number })} />
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
      </div>
      <QueryView query={orders}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (o) => (
                    <Link to={`${ordersPage(branchId)}/${o.id}`} className="whitespace-nowrap text-accent underline">
                      <bdi dir="ltr">{o.number}</bdi>
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (o) => <OrderStatus status={o.status} /> },
                { header: t('supplier'), cell: (o) => <bdi>{localName(o.supplier, format.language)}</bdi> },
                { header: t('createdAt'), cell: (o) => <bdi>{formatDateTime(o.createdAt, format)}</bdi> },
                { header: t('expectedDate'), cell: (o) => o.expectedDeliveryDate && <bdi>{formatDate(o.expectedDeliveryDate, format)}</bdi> },
                { header: t('lineCount'), numeric: true, cell: (o) => formatNumber(o.lineCount, format) },
                { header: t('total'), numeric: true, cell: (o) => <bdi>{formatMoney(o.totalAmount, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
