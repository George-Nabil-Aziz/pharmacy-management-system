import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { localName } from '../../lib/localName';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { Combobox } from '../../ui/Combobox';
import { SelectField } from '../../ui/Field';
import { CATALOG, categoryPaths, CLASSES, MORE_FILTERS, referenceChoices, referencePath, STORAGE, useCategories, useDosageForms, useTaxCategories, type ReferenceItem, type ReferenceKind } from './catalog';

const SORTS = ['tradeNameEn', 'tradeNameAr', 'code', '-createdAt', '-updatedAt'];

/** Filters of the medicine list, kept in the address. */
export function MedicineFilters() {
  const { t } = useTranslation('catalog');
  const language = usePreferences((s) => s.language);
  const { get } = useUrlFilters();
  const categories = useCategories();
  const forms = useDosageForms();
  const taxes = useTaxCategories();
  const names = (items: ReferenceItem[] | undefined) => (items ?? []).map((i) => [i.id, localName(i, language)] as const);
  return (
    <>
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-5">
        <Filter name="status" label={t('common:status')} options={[['Active', t('common:active')], ['Inactive', t('common:inactive')]]} />
        <Filter name="categoryId" label={t('category')} options={[...categoryPaths(categories.data ?? [], language)]} />
        <Filter name="dosageFormId" label={t('dosageForm')} options={names(forms.data)} />
        <Filter name="prescriptionClass" label={t('class')} options={CLASSES.map((c) => [c, t(`classes.${c}`)])} />
        <Filter name="sort" label={t('sort')} empty={t('sorts.tradeNameEn')} options={SORTS.slice(1).map((s) => [s, t(`sorts.${s}`)])} />
      </div>
      <details open={MORE_FILTERS.some((name) => get(name) !== '') || undefined}>
        <summary className="w-fit cursor-pointer rounded-md px-1 text-accent">{t('moreFilters')}</summary>
        <div className="mt-3 grid gap-4 sm:grid-cols-2 lg:grid-cols-5">
          <ReferenceFilter name="manufacturerId" kind="manufacturers" label={t('manufacturer')} />
          <ReferenceFilter name="activeIngredientId" kind="active-ingredients" label={t('activeIngredient')} />
          <Filter name="storageCondition" label={t('storage')} options={STORAGE.map((s) => [s, t(`storages.${s}`)])} />
          <Filter name="taxCategoryId" label={t('taxCategory')} options={names(taxes.data)} />
          <Filter name="hasBarcode" label={t('barcode')} options={[['true', t('withBarcode')], ['false', t('withoutBarcode')]]} />
        </div>
      </details>
    </>
  );
}

function Filter({ name, label, options, empty }: { name: string; label: string; options: (readonly [value: string, text: string])[]; empty?: string }) {
  const { t } = useTranslation();
  const { get, set } = useUrlFilters();
  return (
    <SelectField label={label} value={get(name)} onChange={(e) => set({ [name]: e.target.value })}>
      <option value="">{empty ?? t('all')}</option>
      {options.map(([value, text]) => (
        <option key={value} value={value}>
          {text}
        </option>
      ))}
    </SelectField>
  );
}

/** The address holds only the id, so the name is read for a page opened from a link. */
function ReferenceFilter({ name, kind, label }: { name: string; kind: ReferenceKind; label: string }) {
  const language = usePreferences((s) => s.language);
  const { get, set } = useUrlFilters();
  const id = get(name);
  const chosen = useQuery({ queryKey: [...CATALOG, kind, 'detail', id], queryFn: () => apiFetch<ReferenceItem>(`${referencePath(kind)}/${id}`), enabled: id !== '' });
  return (
    <Combobox
      label={label}
      value={id && chosen.data ? { id, label: localName(chosen.data, language) } : null}
      onChange={(choice) => set({ [name]: choice?.id ?? '' })}
      {...referenceChoices(kind, language)}
    />
  );
}
