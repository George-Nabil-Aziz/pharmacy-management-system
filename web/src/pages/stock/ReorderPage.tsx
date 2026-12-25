import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import type { Choice } from '../../ui/Combobox';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { ReorderDialog } from './ReorderDialog';
import { ReorderImportDialog } from './ReorderImportDialog';
import { stockKey, stockPath, useStockCardLink, type ReorderSetting } from './stock';

/** Minimum and maximum of the medicines, the last changed first (US-04-16-AC1). */
export function ReorderPage() {
  const { t } = useTranslation('stock');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const [canManage, canSeeMedicines] = [useCan('inventory.reorder-settings.manage'), useCan('catalog.medicines.read')];
  const medicines = useMedicineChoices();
  const names = useMedicineNames();
  const linkOf = useStockCardLink(branchId);
  const { get, set } = useUrlFilters();
  const [open, setOpen] = useState<{ medicine?: Choice } | 'import' | null>(null);
  const filters = { medicineId: get('medicineId'), page: get('page') };
  const settings = useQuery({
    queryKey: [...stockKey(branchId), 'reorder-settings', filters],
    queryFn: () => apiFetch<Page<ReorderSetting>>(withQuery(`${stockPath(branchId)}/reorder-settings`, filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const change = (s: ReorderSetting) => {
    const label = names(s.medicine).primary;
    return (
      <Button variant="quiet" aria-label={t('reorder.changeOf', { name: label })} onClick={() => setOpen({ medicine: { id: s.medicine.id, label } })}>
        {t('common:edit')}
      </Button>
    );
  };
  return (
    <>
      <PageHeader title={t('reorder.title')} description={t('reorder.help')}>
        {canManage && (
          <>
            <Button variant="secondary" onClick={() => setOpen('import')}>
              {t('import.title')}
            </Button>
            {canSeeMedicines && <Button onClick={() => setOpen({})}>{t('reorder.set')}</Button>}
          </>
        )}
      </PageHeader>
      {canSeeMedicines && (
        <div role="search" className="mb-4 max-w-xl">
          <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
        </div>
      )}
      <QueryView query={settings}>
        {(page) => (
          <>
            <DataTable
              caption={t('reorder.title')}
              rows={page.items.map((s) => ({ ...s, id: s.medicine.id }))}
              empty={t('reorder.empty')}
              columns={[
                { header: t('medicine'), cell: (s) => <MedicineName medicine={s.medicine} to={linkOf(s.id)} /> },
                { header: t('reorder.min'), numeric: true, cell: (s) => formatNumber(s.minQuantity, format) },
                { header: t('reorder.max'), numeric: true, cell: (s) => formatNumber(s.maxQuantity, format) },
                { header: t('packSize'), numeric: true, cell: (s) => formatNumber(s.medicine.packSize, format) },
                { header: t('reorder.alertColumn'), cell: (s) => <Badge tone={s.isActive ? 'good' : 'neutral'}>{t(s.isActive ? 'reorder.on' : 'reorder.off')}</Badge> },
                { header: t('reorder.updatedAt'), cell: (s) => <bdi>{formatDateTime(s.updatedAt, format)}</bdi> },
                ...(canManage ? [{ header: t('common:actions'), cell: change }] : []),
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
      {open === 'import' && <ReorderImportDialog branchId={branchId} onClose={() => setOpen(null)} />}
      {open && open !== 'import' && <ReorderDialog branchId={branchId} medicine={open.medicine} onClose={() => setOpen(null)} />}
    </>
  );
}
