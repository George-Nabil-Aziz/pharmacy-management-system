import type { ReactNode } from 'react';
import type { UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { localName } from '../../lib/localName';
import { usePreferences } from '../../stores/preferences';
import { Combobox, type Choice } from '../../ui/Combobox';
import { CheckboxField, SelectField, TextAreaField, TextField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { categoryPaths, flatten, referenceChoices, STORAGE, useCategories, useDosageForms, useTaxCategories, type Category, type Medicine, type ReferenceItem, type TaxCategory } from './catalog';
import type { MedicineValues } from './medicineForm';

interface Lists {
  categories: Category[];
  forms: ReferenceItem[];
  taxes: TaxCategory[];
}

/** Reads the lists the form chooses from before the form opens, so that its selects can show the saved values. */
export function MedicineLists({ children }: { children: (lists: Lists) => ReactNode }) {
  const [categories, forms, taxes] = [useCategories(), useDosageForms(), useTaxCategories()];
  return (
    <QueryView query={categories}>
      {(c) => <QueryView query={forms}>{(f) => <QueryView query={taxes}>{(x) => children({ categories: c, forms: f, taxes: x })}</QueryView>}</QueryView>}
    </QueryView>
  );
}

interface Props {
  /** Both from useApiForm. */
  field: (name: keyof MedicineValues) => UseFormRegisterReturn & { error?: string };
  register: (name: 'allowSplitPack' | 'protectFromLight') => UseFormRegisterReturn;
  manufacturer: Choice | null;
  onManufacturer: (choice: Choice | null) => void;
  lists: Lists;
  /** The medicine that is edited; nothing for a new one. */
  current?: Medicine;
}

const GRID = 'grid items-start gap-4 sm:grid-cols-2';

/** Inputs of a medicine, used to create and to edit it. */
export function MedicineFields({ field, register, manufacturer, onManufacturer, lists, current }: Props) {
  const { t } = useTranslation('catalog');
  const language = usePreferences((s) => s.language);
  const paths = categoryPaths(lists.categories, language);
  const defaultTax = lists.taxes.find((c) => c.isDefault);

  /** The active entries, and the one the medicine already has although it was deactivated since. */
  const options = (items: (ReferenceItem | Category)[], chosen: string | undefined, name = (i: ReferenceItem | Category) => localName(i, language)) =>
    items
      .filter((i) => i.isActive || i.id === chosen)
      .map((i) => (
        <option key={i.id} value={i.id}>
          {name(i)}
        </option>
      ));

  return (
    <>
      <Section title={t('sections.identity')}>
        <div className={GRID}>
          <TextField label={t('tradeNameEn')} dir="ltr" maxLength={200} {...field('tradeNameEn')} />
          <TextField label={t('tradeNameAr')} dir="rtl" maxLength={200} {...field('tradeNameAr')} />
          <TextField label={t('genericName')} dir="auto" maxLength={300} {...field('genericName')} />
          <TextField label={t('code')} hint={current ? undefined : t('codeHint')} dir="ltr" maxLength={20} {...field('code')} />
          <SelectField label={t('category')} {...field('categoryId')}>
            <option value="">{t('common:choose')}</option>
            {options(flatten(lists.categories), current?.categoryId, (c) => paths.get(c.id)!)}
          </SelectField>
          <SelectField label={t('dosageForm')} {...field('dosageFormId')}>
            <option value="">{t('common:choose')}</option>
            {options(lists.forms, current?.dosageFormId)}
          </SelectField>
          <Combobox label={t('manufacturer')} error={field('manufacturer').error} value={manufacturer} onChange={onManufacturer} {...referenceChoices('manufacturers', language)} />
          <SelectField label={t('taxCategory')} {...field('taxCategoryId')}>
            {!current && <option value="">{t('defaultTax', { name: defaultTax ? localName(defaultTax, language) : '' })}</option>}
            {options(current ? lists.taxes : lists.taxes.filter((c) => !c.isDefault), current?.taxCategoryId)}
          </SelectField>
        </div>
      </Section>

      <Section title={t('sections.pack')}>
        <div className={GRID}>
          <TextField label={t('packSize')} hint={t('packSizeHint')} dir="ltr" inputMode="numeric" {...field('packSize')} />
          <TextField label={t('packDescription')} hint={t('packDescriptionHint')} dir="auto" maxLength={100} {...field('packDescription')} />
          <TextField label={t('baseUnitNameEn')} hint={t('baseUnitNameEnHint')} dir="ltr" maxLength={30} {...field('baseUnitNameEn')} />
          <TextField label={t('baseUnitNameAr')} hint={t('baseUnitNameArHint')} dir="rtl" maxLength={30} {...field('baseUnitNameAr')} />
          <TextField label={t('strengthText')} hint={t('strengthTextHint')} dir="ltr" maxLength={100} {...field('strengthText')} />
          <TextField label={t('defaultMinStock')} hint={t('defaultMinStockHint')} dir="ltr" inputMode="numeric" {...field('defaultMinStock')} />
          <CheckboxField label={t('allowSplitPack')} {...register('allowSplitPack')} />
        </div>
      </Section>

      <Section title={t('sections.storage')}>
        <div className={GRID}>
          <SelectField label={t('storage')} {...field('storageCondition')}>
            {STORAGE.map((s) => (
              <option key={s} value={s}>
                {t(`storages.${s}`)}
              </option>
            ))}
          </SelectField>
          <div className="sm:pt-8">
            <CheckboxField label={t('protectFromLight')} {...register('protectFromLight')} />
          </div>
          <TextAreaField label={t('storageInstructionsAr')} dir="rtl" maxLength={500} {...field('storageInstructionsAr')} />
          <TextAreaField label={t('storageInstructionsEn')} dir="ltr" maxLength={500} {...field('storageInstructionsEn')} />
          <TextAreaField label={t('descriptionAr')} dir="rtl" maxLength={2000} {...field('descriptionAr')} />
          <TextAreaField label={t('descriptionEn')} dir="ltr" maxLength={2000} {...field('descriptionEn')} />
        </div>
      </Section>
    </>
  );
}
