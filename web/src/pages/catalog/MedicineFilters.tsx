import { useTranslation } from 'react-i18next';
import { localName } from '../../lib/localName';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { SelectField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { categoryPaths, CLASSES, MORE_FILTERS, referenceChoices, STORAGE, useCategories, useDosageForms, useTaxCategories, type ReferenceItem } from './catalog';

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
          <FilterCombobox name="manufacturerId" label={t('manufacturer')} {...referenceChoices('manufacturers', language)} />
          <FilterCombobox name="activeIngredientId" label={t('activeIngredient')} {...referenceChoices('active-ingredients', language)} />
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
