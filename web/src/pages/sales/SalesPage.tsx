import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { formatDateTime, formatMoney, toWesternDigits } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { useUserList } from '../users/users';
import { METHODS, salesKey, salesPage, salesPath, STATUSES, type SaleListItem } from './sales';
import { SaleStatus } from './SaleStatus';

const FILTERS = ['invoiceNumber', 'from', 'to', 'cashierUserId', 'medicineId', 'paymentMethod', 'status', 'sort', 'page'];
const SORTS = ['-completedAt', 'completedAt', '-totalAmount', 'totalAmount'];

/** The completed sales of a branch, newest first (US-06-18). */
export function SalesPage() {
  const { t } = useTranslation('sales');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicines = useMedicineChoices();
  const users = useUserList();
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const sales = useQuery({
    queryKey: [...salesKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<SaleListItem>>(withQuery(salesPath(branchId), { ...filters, invoiceNumber: toWesternDigits(filters.invoiceNumber) })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const options = (name: string, label: string, values: readonly string[], text: string) => (
    <SelectField label={label} value={get(name)} onChange={(e) => set({ [name]: e.target.value })}>
      <option value="">{t('common:all')}</option>
      {values.map((v) => (
        <option key={v} value={v}>
          {t(`${text}.${v}`)}
        </option>
      ))}
    </SelectField>
  );
  return (
    <>
      <PageHeader title={t('title')} />
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SearchField label={t('searchNumber')} value={get('invoiceNumber')} onSearch={(invoiceNumber) => set({ invoiceNumber })} />
        <TextField label={t('from')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
        {users && (
          <SelectField label={t('cashier')} value={get('cashierUserId')} onChange={(e) => set({ cashierUserId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {users.map((u) => (
              <option key={u.id} value={u.id}>
                {u.fullName}
              </option>
            ))}
          </SelectField>
        )}
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
        {options('paymentMethod', t('paidWith'), METHODS, 'methods')}
        {options('status', t('common:status'), STATUSES, 'statuses')}
        <SelectField label={t('sort')} value={get('sort') || SORTS[0]} onChange={(e) => set({ sort: e.target.value === SORTS[0] ? '' : e.target.value })}>
          {SORTS.map((s) => (
            <option key={s} value={s}>
              {t(`sorts.${s}`)}
            </option>
          ))}
        </SelectField>
      </div>
      <QueryView query={sales}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (s) => (
                    <Link to={`${salesPage(branchId)}/${s.id}`} className="whitespace-nowrap text-accent underline">
                      <bdi dir="ltr">{s.invoiceNumber}</bdi>
                    </Link>
                  ),
                },
                { header: t('completedAt'), cell: (s) => <bdi>{formatDateTime(s.completedAt, format)}</bdi> },
                { header: t('cashier'), cell: (s) => <bdi>{s.cashierName}</bdi> },
                { header: t('common:status'), cell: (s) => <SaleStatus status={s.status} /> },
                { header: t('paidWith'), cell: (s) => s.paymentMethods.map((m) => t(`methods.${m}`)).join(' + ') },
                { header: t('total'), numeric: true, cell: (s) => <bdi>{formatMoney(s.totalAmount, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
