import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import { Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { supplierChoices } from '../suppliers/suppliers';
import { invoicesKey, invoicesPage, invoicesPath, STATUSES, type InvoiceListItem } from './invoices';
import { InvoiceTable } from './InvoiceTable';

const FILTERS = ['status', 'supplierId', 'number', 'from', 'to', 'page'];

/** The supplier invoices of a branch, drafts first (US-05-13). */
export function InvoicesPage() {
  const { t } = useTranslation('supplierInvoices');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canManage = useCan('procurement.supplier-invoices.manage');
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const invoices = useQuery({
    queryKey: [...invoicesKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<InvoiceListItem>>(withQuery(invoicesPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')}>{canManage && <ButtonLink to={`${invoicesPage(branchId)}/new`}>{t('new')}</ButtonLink>}</PageHeader>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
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
        <TextField label={t('dateFrom')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('dateTo')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <QueryView query={invoices}>
        {(page) => (
          <>
            <InvoiceTable branchId={branchId} caption={t('title')} empty={t('empty')} invoices={page.items} />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
