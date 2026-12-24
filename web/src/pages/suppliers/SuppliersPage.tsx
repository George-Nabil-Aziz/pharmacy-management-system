import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ActiveBadge } from '../../ui/Badge';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { SUPPLIERS, type Supplier } from './suppliers';

/** The suppliers (US-05-01). */
export function SuppliersPage() {
  const { t } = useTranslation('suppliers');
  const format = useFormatSettings();
  const canManage = useCan('procurement.suppliers.manage');
  const { get, set } = useUrlFilters();
  const filters = { search: get('search'), status: get('status'), sort: get('sort'), page: get('page') };
  const suppliers = useQuery({
    queryKey: [...SUPPLIERS, 'list', filters],
    queryFn: () => apiFetch<Page<Supplier>>(withQuery('/suppliers', filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')}>{canManage && <ButtonLink to="/suppliers/new">{t('new')}</ButtonLink>}</PageHeader>
      <div role="search" className="mb-4 grid gap-4 sm:grid-cols-3">
        <SearchField label={t('search')} value={filters.search} onSearch={(search) => set({ search })} />
        <SelectField label={t('common:status')} value={filters.status} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          <option value="Active">{t('common:active')}</option>
          <option value="Inactive">{t('common:inactive')}</option>
        </SelectField>
        <SelectField label={t('sort')} value={filters.sort} onChange={(e) => set({ sort: e.target.value })}>
          <option value="">{t('name')}</option>
          <option value="code">{t('code')}</option>
        </SelectField>
      </div>
      <QueryView query={suppliers}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('name'),
                  cell: (s) => (
                    <Link to={`/suppliers/${s.id}`} className="text-accent underline">
                      <bdi>{localName(s, format.language)}</bdi>
                    </Link>
                  ),
                },
                { header: t('code'), cell: (s) => <bdi dir="ltr">{s.code}</bdi> },
                { header: t('phone'), cell: (s) => <bdi dir="ltr">{s.phone}</bdi> },
                { header: t('paymentTerms'), cell: (s) => t('days', { count: s.paymentTermsDays, number: formatNumber(s.paymentTermsDays, format) }) },
                { header: t('common:status'), cell: (s) => <ActiveBadge active={s.status === 'Active'} /> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
