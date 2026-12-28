import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { orNull } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { usePreferences } from '../../stores/preferences';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { SelectField, TextAreaField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { categoryPaths, useCategories } from '../catalog/catalog';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { stocktakesKey, stocktakesPage, stocktakesPath, TYPES, type Stocktake } from './stocktakes';

const schema = z.object({ type: z.string(), note: z.string().trim().max(1000, 'COMMON.MAX_LENGTH') });

/** Chooses what will be counted. Nothing starts yet (US-04-23-AC1). */
export function NewStocktakePage() {
  const { t } = useTranslation('stocktakes');
  const { branchId } = useParams() as { branchId: string };
  const navigate = useNavigate();
  const queries = useQueryClient();
  const language = usePreferences((s) => s.language);
  const choices = useMedicineChoices(true);
  const names = categoryPaths(useCategories().data ?? [], language);
  const [medicines, setMedicines] = useState<Choice[]>([]);
  const [categories, setCategories] = useState<string[]>([]);
  const { field, form, onSubmit, failure, busy } = useApiForm(schema, { type: 'Cycle', note: '' }, async ({ type, note }) => {
    const scope = type === 'Cycle' ? { medicineIds: medicines.map((m) => m.id), categoryIds: categories } : {};
    const created = await apiFetch<Stocktake>(stocktakesPath(branchId), { method: 'POST', body: { type, note: orNull(note), ...scope } });
    void queries.invalidateQueries({ queryKey: [...stocktakesKey(branchId), 'list'] });
    void navigate(`${stocktakesPage(branchId)}/${created.id}`, { replace: true });
  });
  const isCycle = form.watch('type') === 'Cycle';
  const chosen = [
    ...categories.map((id) => ({ id, label: names.get(id) ?? '', remove: () => setCategories(categories.filter((c) => c !== id)) })),
    ...medicines.map((m) => ({ ...m, remove: () => setMedicines(medicines.filter((x) => x.id !== m.id)) })),
  ];
  return (
    <>
      <PageHeader title={t('new')} description={t('newHelp')} />
      <form onSubmit={onSubmit} noValidate className="max-w-3xl space-y-6">
        <ErrorAlert error={failure} />
        <SelectField label={t('type')} hint={t(isCycle ? 'cycleHelp' : 'fullHelp')} {...field('type')}>
          {TYPES.map((type) => (
            <option key={type} value={type}>
              {t(`types.${type}`)}
            </option>
          ))}
        </SelectField>
        {isCycle && (
          <Section title={t('scope')}>
            <div className="grid items-start gap-4 sm:grid-cols-2">
              <SelectField label={t('addCategory')} hint={t('categoryHint')} value="" onChange={(e) => e.target.value && setCategories([...categories, e.target.value])}>
                <option value="">{t('common:choose')}</option>
                {[...names].map(([id, name]) => (
                  <option key={id} value={id} disabled={categories.includes(id)}>
                    {name}
                  </option>
                ))}
              </SelectField>
              <Combobox label={t('addMedicine')} hint={t('medicineHint')} {...choices} value={null} onChange={(m) => m && !medicines.some((x) => x.id === m.id) && setMedicines([...medicines, m])} />
            </div>
            <ul aria-label={t('scope')} className="mt-4 divide-y divide-line empty:hidden">
              {chosen.map((c) => (
                <li key={c.id} className="flex items-center justify-between gap-3 py-2">
                  <bdi>{c.label}</bdi>
                  <Button variant="quiet" aria-label={t('removeOne', { name: c.label })} onClick={c.remove}>
                    {t('remove')}
                  </Button>
                </li>
              ))}
            </ul>
          </Section>
        )}
        <TextAreaField label={t('note')} maxLength={1000} {...field('note')} />
        <div className="flex flex-wrap gap-3">
          <Button type="submit" busy={busy}>
            {t('create')}
          </Button>
          <ButtonLink variant="secondary" to={stocktakesPage(branchId)}>
            {t('common:cancel')}
          </ButtonLink>
        </div>
      </form>
    </>
  );
}
