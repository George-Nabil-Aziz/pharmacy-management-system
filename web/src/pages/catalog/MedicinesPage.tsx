import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { apiExport } from '../../api/files';
import { useActiveBranch, useCan } from '../../auth/session';
import { formatMoney } from '../../lib/format';
import { localized } from '../../lib/localName';
import { saveFile } from '../../lib/saveFile';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ErrorAlert } from '../../ui/Alert';
import { ActiveBadge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ExportStarted } from '../exports/ExportStarted';
import { FILTERS, MEDICINES, type MedicineListItem } from './catalog';
import { MedicineFilters } from './MedicineFilters';

const SEARCH_LIMIT = 50;

/** The medicines, page by page with filters, or the best matches of a search (US-03-11, US-03-12). */
export function MedicinesPage() {
  const { t } = useTranslation('catalog');
  const canCreate = useCan('catalog.medicines.create');
  const canImport = useCan('catalog.medicines.import');
  const canExport = useCan('catalog.medicines.export');
  const branch = useActiveBranch();
  const { get, set } = useUrlFilters();
  const search = get('search');
  const filters = Object.fromEntries([...FILTERS, 'page'].map((name) => [name, get(name)]));

  const list = useQuery({
    queryKey: [...MEDICINES, 'list', filters],
    queryFn: () => apiFetch<Page<MedicineListItem>>(withQuery('/catalog/medicines', filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
    enabled: !search,
  });
  const found = useQuery({
    queryKey: [...MEDICINES, 'search', search],
    queryFn: () => apiFetch<{ items: MedicineListItem[] }>(withQuery('/catalog/medicines/search', { q: search, includeInactive: 'true', limit: SEARCH_LIMIT })),
    placeholderData: keepPreviousData,
    staleTime: 0,
    enabled: search !== '',
  });

  /** With the filters of the list; a large file is made in the background. */
  const file = useMutation({
    mutationFn: async () => {
      const made = await apiExport(withQuery('/catalog/medicines/export', { format: 'csv', ...filters, page: undefined }));
      if (made) saveFile(made, 'medicines.csv');
      return { inBackground: made === null };
    },
  });

  return (
    <>
      <PageHeader title={t('title')}>
        {branch && (
          <ButtonLink to={`/b/${branch.id}/catalog/shelf-labels`} variant="secondary">
            {t('shelfLabels')}
          </ButtonLink>
        )}
        {canExport && !search && (
          <Button variant="secondary" busy={file.isPending} onClick={() => file.mutate()}>
            {t('export')}
          </Button>
        )}
        {canImport && (
          <ButtonLink to="/catalog/medicines/import" variant="secondary">
            {t('import')}
          </ButtonLink>
        )}
        {canCreate && <ButtonLink to="/catalog/medicines/new">{t('new')}</ButtonLink>}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        <ErrorAlert error={file.error} />
        {file.data?.inBackground && <ExportStarted />}
      </div>
      <div role="search" className="mb-4 space-y-4">
        <div className="max-w-xl">
          <SearchField label={t('search')} value={search} onSearch={(text) => set({ search: text })} />
        </div>
        {search ? <p className="text-sm text-muted">{t('searchHelp', { limit: SEARCH_LIMIT })}</p> : <MedicineFilters />}
      </div>
      {search ? (
        <QueryView query={found}>{({ items }) => <MedicineTable rows={items} />}</QueryView>
      ) : (
        <QueryView query={list}>
          {(page) => (
            <>
              <MedicineTable rows={page.items} />
              <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
            </>
          )}
        </QueryView>
      )}
    </>
  );
}

function MedicineTable({ rows }: { rows: MedicineListItem[] }) {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  return (
    <DataTable
      caption={t('title')}
      rows={rows}
      empty={t('empty')}
      columns={[
        { header: t('medicine'), cell: (m) => <MedicineName medicine={m} to={`/catalog/medicines/${m.id}`} /> },
        { header: t('strength'), cell: (m) => <bdi dir="ltr">{m.strengthText}</bdi> },
        { header: t('dosageForm'), cell: (m) => localized(m.dosageForm, format.language) },
        { header: t('class'), cell: (m) => t(`classes.${m.prescriptionClass}`) },
        { header: t('barcode'), cell: (m) => <bdi dir="ltr">{m.primaryBarcode}</bdi> },
        { header: t('packPrice'), numeric: true, cell: (m) => <bdi>{formatMoney(m.price.packPrice, format, 4)}</bdi> },
        { header: t('common:status'), cell: (m) => <ActiveBadge active={m.status === 'Active'} /> },
      ]}
    />
  );
}
