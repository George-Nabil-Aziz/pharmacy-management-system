import { useMutation, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { apiFetchBlob } from '../../api/files';
import { useCan } from '../../auth/session';
import { dayIn } from '../../lib/format';
import { saveFile } from '../../lib/saveFile';
import { useCursorList } from '../../lib/useCursorList';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import type { Page } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { FlagFilter } from './FlagFilter';
import { Movements } from './Movements';
import { MOVEMENT_TYPES, stockKey, stockPage, stockPath, type Batch, type Movement } from './stock';

/** Every movement of a medicine with the balance after it, and the same as a file (US-04-08). */
export function StockCardPage() {
  const { t } = useTranslation('stock');
  const { branchId, medicineId } = useParams() as { branchId: string; medicineId: string };
  const format = useFormatSettings();
  const [canSeeMedicines, canSeeBatches, canExport] = [useCan('catalog.medicines.read'), useCan('inventory.batches.read'), useCan('reports.export')];
  const medicines = useMedicineChoices();
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(['batchId', 'type', 'from', 'to', 'newestFirst'].map((name) => [name, get(name)]));
  const path = `${stockPath(branchId)}/medicines/${medicineId}/stock-card`;
  const name = useQuery({ queryKey: [...medicines.queryKey, 'name', medicineId], queryFn: () => medicines.load(medicineId), enabled: canSeeMedicines });
  const batches = useQuery({
    queryKey: [...stockKey(branchId), 'batches', { medicineId }],
    queryFn: () => apiFetch<Page<Batch>>(withQuery(`${stockPath(branchId)}/batches`, { medicineId, pageSize: 100 })),
    enabled: canSeeBatches,
  });
  const movements = useCursorList<Movement>([...stockKey(branchId), 'card', medicineId], path, filters);
  const download = useMutation({
    mutationFn: async () => saveFile(await apiFetchBlob(withQuery(`${path}/export`, { ...filters, lang: format.language }), {}), `stock-card-${dayIn(format.timeZone)}.csv`),
  });
  return (
    <>
      <PageHeader title={name.data ?? t('card.title')} description={name.data === undefined ? t('card.help') : `${t('card.title')}. ${t('card.help')}`}>
        {canSeeBatches && (
          <ButtonLink to={`${stockPage(branchId)}/batches?medicineId=${medicineId}`} variant="secondary">
            {t('batches.title')}
          </ButtonLink>
        )}
        {canExport && (
          <Button variant="secondary" busy={download.isPending} onClick={() => download.mutate()}>
            {t('card.download')}
          </Button>
        )}
      </PageHeader>
      <div role="search" className="mb-4 space-y-4">
        <div className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {batches.data && (
            <SelectField label={t('batch')} value={get('batchId')} onChange={(e) => set({ batchId: e.target.value })}>
              <option value="">{t('common:all')}</option>
              {batches.data.items.map((b) => (
                <option key={b.id} value={b.id}>
                  {b.batchNumber}
                </option>
              ))}
            </SelectField>
          )}
          <SelectField label={t('card.type')} value={get('type')} onChange={(e) => set({ type: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {MOVEMENT_TYPES.map((type) => (
              <option key={type} value={type}>
                {t(`types.${type}`)}
              </option>
            ))}
          </SelectField>
          <TextField label={t('from')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
          <TextField label={t('to')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
        </div>
        <FlagFilter name="newestFirst" label={t('card.newestFirst')} />
      </div>
      <div className="mb-4 empty:hidden">
        <ErrorAlert error={download.error} />
      </div>
      <QueryView query={movements}>
        {(rows) => (
          <>
            <Movements branchId={branchId} caption={t('card.title')} empty={t('card.empty')} rows={rows} />
            <LoadMore query={movements} />
          </>
        )}
      </QueryView>
    </>
  );
}
