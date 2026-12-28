import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert } from '../../ui/Alert';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { REASONS, returnsKey, returnsPage, returnsPath, STATUSES, type SupplierReturnListItem } from './supplierReturns';
import { SupplierReturnStatus } from './SupplierReturnStatus';

const FILTERS = ['status', 'supplierId', 'reasonCode', 'number', 'medicineId', 'from', 'to', 'page'];

/** The returns of a branch to its suppliers, drafts first (US-05-16). */
export function SupplierReturnsPage() {
  const { t } = useTranslation('supplierReturns');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canCreate = useCan('procurement.supplier-returns.create');
  const message = useHistoryMessage();
  const medicines = useMedicineChoices(true);
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const returns = useQuery({
    queryKey: [...returnsKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<SupplierReturnListItem>>(withQuery(returnsPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const choice = (name: string, label: string, texts: string, values: readonly string[]) => (
    <SelectField label={label} value={get(name)} onChange={(e) => set({ [name]: e.target.value })}>
      <option value="">{t('common:all')}</option>
      {values.map((v) => (
        <option key={v} value={v}>
          {t(`${texts}.${v}`)}
        </option>
      ))}
    </SelectField>
  );
  return (
    <>
      <PageHeader title={t('title')}>{canCreate && <ButtonLink to={`${returnsPage(branchId)}/new`}>{t('new')}</ButtonLink>}</PageHeader>
      <div className="mb-4 empty:hidden">{message && <Alert>{t(`messages.${message}`)}</Alert>}</div>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SearchField label={t('searchNumber')} value={get('number')} onSearch={(number) => set({ number })} />
        {choice('status', t('common:status'), 'statuses', STATUSES)}
        {choice('reasonCode', t('reason'), 'reasons', REASONS)}
        <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
        <TextField type="date" label={t('postedFrom')} max={get('to') || undefined} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
        <TextField type="date" label={t('postedTo')} min={get('from') || undefined} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <QueryView query={returns}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (r) => (
                    <Link to={`${returnsPage(branchId)}/${r.id}`} className="whitespace-nowrap text-accent underline">
                      {r.number ? <bdi dir="ltr">{r.number}</bdi> : t('draftOf', { date: formatDate(r.createdAt, format) })}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (r) => <SupplierReturnStatus status={r.status} /> },
                { header: t('supplier'), cell: (r) => <bdi>{localName(r.supplier, format.language)}</bdi> },
                { header: t('reason'), cell: (r) => t(`reasons.${r.reasonCode}`) },
                { header: t('postedOn'), cell: (r) => r.businessDate && <bdi>{formatDate(r.businessDate, format)}</bdi> },
                { header: t('batchCount'), numeric: true, cell: (r) => formatNumber(r.lineCount, format) },
                { header: t('total'), numeric: true, cell: (r) => <bdi>{formatMoney(r.totalValue, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
