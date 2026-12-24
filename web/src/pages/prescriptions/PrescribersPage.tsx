import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { useApiForm } from '../../lib/useApiForm';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert } from '../../ui/Alert';
import { ActiveBadge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { CheckboxField, SearchField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { PrescriberFields } from './PrescriberFields';
import { PRESCRIBERS, prescriberSchema, prescriberValues, type Prescriber } from './prescribers';

/** The doctors who write prescriptions (US-08-02). */
export function PrescribersPage() {
  const { t } = useTranslation('prescriptions');
  const queries = useQueryClient();
  const [canCreate, canManage] = [useCan('prescriptions.prescriptions.create'), useCan('prescriptions.prescribers.manage')];
  const { get, set } = useUrlFilters();
  const [open, setOpen] = useState<{ action: 'edit' | 'deactivate'; id: string } | 'new' | null>(null);
  const [possibleDuplicate, setPossibleDuplicate] = useState<string | null>(null);
  const filters = { q: get('q'), includeInactive: get('includeInactive'), page: get('page') };
  const prescribers = useQuery({
    queryKey: [...PRESCRIBERS, 'list', filters],
    queryFn: () => apiFetch<Page<Prescriber>>(withQuery('/prescribers', filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const refresh = () => queries.invalidateQueries({ queryKey: PRESCRIBERS });
  const saved = async (prescriber: Prescriber) => {
    setPossibleDuplicate(prescriber.warnings?.includes('PRESCRIPTIONS.POSSIBLE_DUPLICATE_PRESCRIBER') ? prescriber.fullName : null);
    setOpen(null);
    await refresh();
  };
  const chosen = open && open !== 'new' ? prescribers.data?.items.find((p) => p.id === open.id) : undefined;
  return (
    <>
      <PageHeader title={t('prescribers.title')}>{canCreate && <Button onClick={() => setOpen('new')}>{t('prescribers.add')}</Button>}</PageHeader>
      <div role="search" className="mb-4 max-w-xl space-y-3">
        <SearchField label={t('prescribers.search')} value={filters.q} onSearch={(q) => set({ q })} />
        <CheckboxField label={t('prescribers.includeInactive')} checked={filters.includeInactive === 'true'} onChange={(e) => set({ includeInactive: e.target.checked ? 'true' : '' })} />
      </div>
      <div className="mb-4 empty:hidden">{possibleDuplicate && <Alert tone="warning">{t('prescribers.possibleDuplicate', { name: possibleDuplicate })}</Alert>}</div>
      <QueryView query={prescribers}>
        {(page) => (
          <>
            <DataTable
              caption={t('prescribers.title')}
              rows={page.items}
              empty={t('prescribers.empty')}
              columns={[
                { header: t('prescribers.fullName'), cell: (p) => <bdi>{p.fullName}</bdi> },
                { header: t('prescribers.specialty'), cell: (p) => <bdi>{p.specialty}</bdi> },
                { header: t('prescribers.clinicName'), cell: (p) => <bdi>{p.clinicName}</bdi> },
                { header: t('prescribers.phone'), cell: (p) => <bdi dir="ltr">{p.phone}</bdi> },
                { header: t('prescribers.licenseNumber'), cell: (p) => <bdi dir="ltr">{p.licenseNumber}</bdi> },
                { header: t('common:status'), cell: (p) => <ActiveBadge active={p.isActive} /> },
                ...(canManage
                  ? [
                      {
                        header: t('common:actions'),
                        cell: (p: Prescriber) => (
                          <div className="flex flex-wrap gap-2">
                            <Button variant="quiet" aria-label={t('prescribers.editOf', { name: p.fullName })} onClick={() => setOpen({ action: 'edit', id: p.id })}>
                              {t('common:edit')}
                            </Button>
                            {p.isActive && (
                              <Button variant="quiet" aria-label={t('prescribers.deactivateOf', { name: p.fullName })} onClick={() => setOpen({ action: 'deactivate', id: p.id })}>
                                {t('common:deactivate')}
                              </Button>
                            )}
                          </div>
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
      {(open === 'new' || (open?.action === 'edit' && chosen)) && <PrescriberDialog key={chosen?.eTag} prescriber={chosen} onSaved={saved} onReload={refresh} onClose={() => setOpen(null)} />}
      {open !== 'new' && open?.action === 'deactivate' && chosen && (
        <ConfirmDialog
          title={t('prescribers.deactivateOf', { name: chosen.fullName })}
          confirmLabel={t('common:deactivate')}
          danger
          onReload={refresh}
          onClose={() => setOpen(null)}
          onConfirm={async () => saved(await apiFetch<Prescriber>(`/prescribers/${chosen.id}/deactivate`, { method: 'POST', ifMatch: chosen.eTag }))}
        >
          <p>{t('prescribers.deactivateHelp')}</p>
        </ConfirmDialog>
      )}
    </>
  );
}

function PrescriberDialog({ prescriber, onSaved, onReload, onClose }: { prescriber?: Prescriber; onSaved: (prescriber: Prescriber) => Promise<unknown>; onReload: () => unknown; onClose: () => void }) {
  const { t } = useTranslation('prescriptions');
  const { field, onSubmit, failure, busy } = useApiForm(prescriberSchema, prescriberValues(prescriber), async (body) =>
    onSaved(await apiFetch<Prescriber>(prescriber ? `/prescribers/${prescriber.id}` : '/prescribers', { method: prescriber ? 'PATCH' : 'POST', body, ifMatch: prescriber?.eTag })),
  );
  return (
    <FormDialog title={t(prescriber ? 'prescribers.edit' : 'prescribers.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      {prescriber && <p className="text-muted">{t('prescribers.editHelp')}</p>}
      <PrescriberFields field={field} />
    </FormDialog>
  );
}
