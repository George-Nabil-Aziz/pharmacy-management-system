import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { asText, wholeOrNull, wholeText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { useRecord } from '../../lib/useRecord';
import { Button } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import type { Page } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { CheckboxField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { stockKey, stockPath, type ReorderSetting } from './stock';

interface Props {
  branchId: string;
  /** Without it, the medicine is chosen first. */
  medicine?: Choice;
  onClose: () => void;
}

/** Sets the levels of a medicine, starting from those it already has (US-04-16-AC1). */
export function ReorderDialog({ branchId, medicine, onClose }: Props) {
  const { t } = useTranslation('stock');
  const choices = useMedicineChoices();
  const [chosen, setChosen] = useState<Choice | null>(medicine ?? null);
  const { query, version, reload } = useRecord<Page<ReorderSetting>>(
    [...stockKey(branchId), 'reorder-setting', chosen?.id],
    chosen && withQuery(`${stockPath(branchId)}/reorder-settings`, { medicineId: chosen.id }),
  );
  if (chosen && query.data) return <LevelsDialog key={version} branchId={branchId} medicine={chosen} setting={query.data.data.items[0]} onReload={reload} onClose={onClose} />;
  return (
    <Dialog title={t('reorder.set')} onClose={onClose}>
      {chosen ? <QueryView query={query}>{() => null}</QueryView> : <Combobox label={t('medicine')} {...choices} value={null} onChange={setChosen} />}
      <DialogActions>
        <Button variant="secondary" onClick={onClose}>
          {t('common:cancel')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}

const MAX = 1_000_000;
const level = wholeText(0, MAX, 'INVENTORY.REORDER_SETTING_INVALID');
const schema = z.object({ minQuantity: level, maxQuantity: level, isActive: z.boolean() });

function LevelsDialog({ branchId, medicine, setting, onReload, onClose }: Props & { medicine: Choice; setting?: ReorderSetting; onReload: () => unknown }) {
  const { t } = useTranslation('stock');
  const queries = useQueryClient();
  const values = { minQuantity: asText(setting?.minQuantity), maxQuantity: asText(setting?.maxQuantity), isActive: setting?.isActive ?? true };
  const { field, register, onSubmit, failure, busy } = useApiForm(schema, values, async ({ minQuantity, maxQuantity, isActive }) => {
    const body = { minQuantity: wholeOrNull(minQuantity), maxQuantity: wholeOrNull(maxQuantity), isActive };
    await apiFetch(`${stockPath(branchId)}/reorder-settings/${medicine.id}`, { method: 'PUT', body, ifMatch: setting?.etag });
    onClose();
    void queries.invalidateQueries({ queryKey: stockKey(branchId) });
  });
  return (
    <FormDialog title={t('reorder.set')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <p className="font-medium">
        <bdi>{medicine.label}</bdi>
      </p>
      <TextField label={t('reorder.minUnits')} hint={t('reorder.minHint')} dir="ltr" inputMode="numeric" data-autofocus {...field('minQuantity')} />
      <TextField label={t('reorder.maxUnits')} hint={t('reorder.maxHint')} dir="ltr" inputMode="numeric" {...field('maxQuantity')} />
      <CheckboxField label={t('reorder.alert')} {...register('isActive')} />
      <p className="text-sm text-muted">{t('reorder.alertHelp')}</p>
    </FormDialog>
  );
}
