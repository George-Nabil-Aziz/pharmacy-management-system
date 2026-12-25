import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { Button, ButtonLink } from '../../ui/Button';
import type { Choice } from '../../ui/Combobox';
import { DataTable } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReorderDialog } from './ReorderDialog';
import { stockKey, stockPage, stockPath, useStockCardLink, type LowStock } from './stock';

/** What to order: medicines with less sellable stock than their minimum (US-04-16-AC6). */
export function LowStockPage() {
  const { t } = useTranslation('stock');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canManage = useCan('inventory.reorder-settings.manage');
  const names = useMedicineNames();
  const linkOf = useStockCardLink(branchId);
  const [changing, setChanging] = useState<Choice | null>(null);
  const low = useQuery({ queryKey: [...stockKey(branchId), 'low'], queryFn: () => apiFetch<{ items: LowStock[] }>(`${stockPath(branchId)}/low-stock`), staleTime: 0 });
  const quantity = (value: number | null) => (value === null ? '—' : formatNumber(value, format));
  const change = (l: LowStock) => {
    const label = names(l.medicine).primary;
    return (
      <Button variant="quiet" aria-label={t('reorder.changeOf', { name: label })} onClick={() => setChanging({ id: l.medicine.id, label })}>
        {t('low.change')}
      </Button>
    );
  };
  return (
    <>
      <PageHeader title={t('low.title')} description={t('low.help')}>
        <ButtonLink to={`${stockPage(branchId)}/reorder-settings`} variant="secondary">
          {t('reorder.title')}
        </ButtonLink>
      </PageHeader>
      <QueryView query={low}>
        {({ items }) => (
          <DataTable
            caption={t('low.title')}
            rows={items.map((l) => ({ ...l, id: l.medicine.id }))}
            empty={t('low.empty')}
            columns={[
              { header: t('medicine'), cell: (l) => <MedicineName medicine={l.medicine} to={linkOf(l.id)} /> },
              { header: t('sellable'), numeric: true, cell: (l) => quantity(l.sellable) },
              { header: t('reorder.min'), numeric: true, cell: (l) => quantity(l.minQuantity) },
              { header: t('reorder.max'), numeric: true, cell: (l) => quantity(l.maxQuantity) },
              { header: t('low.suggestedUnits'), numeric: true, cell: (l) => quantity(l.suggestedQuantity) },
              { header: t('low.suggestedPacks'), numeric: true, cell: (l) => quantity(l.suggestedPacks) },
              { header: t('low.since'), cell: (l) => (l.lowStockSince ? <bdi>{formatDateTime(l.lowStockSince, format)}</bdi> : t('low.justNow')) },
              ...(canManage ? [{ header: t('common:actions'), cell: change }] : []),
            ]}
          />
        )}
      </QueryView>
      {changing && <ReorderDialog branchId={branchId} medicine={changing} onClose={() => setChanging(null)} />}
    </>
  );
}
