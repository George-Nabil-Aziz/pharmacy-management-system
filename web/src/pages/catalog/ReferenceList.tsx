import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { asText, requiredText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ActiveBadge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { CATALOG, referencePath, type ReferenceItem, type ReferenceKind } from './catalog';
import { ReferenceActions } from './ReferenceActions';

/** The column only one of the lists has, and how long its names may be. */
const EXTRA: Record<ReferenceKind, { extra?: 'countryCode' | 'code'; nameLength: number }> = {
  manufacturers: { extra: 'countryCode', nameLength: 150 },
  'active-ingredients': { nameLength: 200 },
  'dosage-forms': { extra: 'code', nameLength: 100 },
};

/** Manufacturers, active ingredients or dosage forms (US-03-01). */
export function ReferenceList({ kind }: { kind: ReferenceKind }) {
  const { t } = useTranslation('catalog');
  const queries = useQueryClient();
  const canManage = useCan('catalog.reference-data.manage');
  const { get, set } = useUrlFilters();
  const [editing, setEditing] = useState<string | null>(null);
  const filters = { q: get('q'), isActive: get('isActive'), page: get('page') };
  const items = useQuery({
    queryKey: [...CATALOG, kind, 'list', filters],
    queryFn: () => apiFetch<Page<ReferenceItem>>(withQuery(referencePath(kind), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const { extra } = EXTRA[kind];
  const refresh = () => queries.invalidateQueries({ queryKey: CATALOG });
  const edited = items.data?.items.find((i) => i.id === editing);
  return (
    <>
      <div role="search" className="mb-4 grid items-end gap-4 sm:grid-cols-3">
        <SearchField label={t('reference.search')} value={filters.q} onSearch={(q) => set({ q })} />
        <SelectField label={t('common:status')} value={filters.isActive} onChange={(e) => set({ isActive: e.target.value })}>
          <option value="">{t('common:all')}</option>
          <option value="true">{t('common:active')}</option>
          <option value="false">{t('common:inactive')}</option>
        </SelectField>
        {canManage && (
          <div>
            <Button onClick={() => setEditing('new')}>{t(`reference.add.${kind}`)}</Button>
          </div>
        )}
      </div>
      <QueryView query={items}>
        {(page) => (
          <>
            <DataTable
              caption={t(`reference.lists.${kind}`)}
              rows={page.items}
              empty={t('reference.empty')}
              columns={[
                { header: t('nameAr'), cell: (i) => <bdi>{i.nameAr}</bdi> },
                { header: t('nameEn'), cell: (i) => <bdi>{i.nameEn}</bdi> },
                ...(extra ? [{ header: t(`reference.${extra}`), cell: (i: ReferenceItem) => <bdi dir="ltr">{i[extra]}</bdi> }] : []),
                { header: t('common:status'), cell: (i) => <ActiveBadge active={i.isActive} /> },
                ...(canManage
                  ? [
                      {
                        header: t('common:actions'),
                        cell: (i: ReferenceItem) => (
                          <ReferenceActions item={i} path={referencePath(kind)} actions={[i.isActive ? 'deactivate' : 'reactivate', 'delete']} onEdit={() => setEditing(i.id)} onChanged={refresh} />
                        ),
                      },
                    ]
                  : []),
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
      {editing && (editing === 'new' || edited) && <ReferenceDialog key={edited?.etag} kind={kind} item={edited} onChanged={refresh} onClose={() => setEditing(null)} />}
    </>
  );
}

function ReferenceDialog({ kind, item, onChanged, onClose }: { kind: ReferenceKind; item?: ReferenceItem; onChanged: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('catalog');
  const { extra, nameLength } = EXTRA[kind];
  const schema = z.object({ nameAr: z.string(), nameEn: requiredText, countryCode: z.string().trim().toUpperCase(), code: z.string().trim().toUpperCase() });
  const { field, onSubmit, failure, busy } = useApiForm(schema, { nameAr: asText(item?.nameAr), nameEn: asText(item?.nameEn), countryCode: asText(item?.countryCode), code: asText(item?.code) }, async (body) => {
    await apiFetch(item ? `${referencePath(kind)}/${item.id}` : referencePath(kind), { method: item ? 'PUT' : 'POST', body, ifMatch: item?.etag });
    onClose();
    await onChanged();
  });
  return (
    <FormDialog title={t(item ? 'common:edit' : `reference.add.${kind}`)} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onChanged}>
      <TextField label={t('nameAr')} dir="rtl" maxLength={nameLength} {...field('nameAr')} />
      <TextField label={t('nameEn')} dir="ltr" maxLength={nameLength} {...field('nameEn')} />
      {extra && <TextField label={t(`reference.${extra}`)} hint={t(`reference.${extra}Hint`)} dir="ltr" maxLength={extra === 'code' ? 30 : 2} {...field(extra)} />}
    </FormDialog>
  );
}
