import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useWatch, type Control } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { apiFetch, hasCode } from '../../api/client';
import { useCan } from '../../auth/session';
import { orNull } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedForm } from '../../ui/UnsavedWarning';
import { BarcodeConflict } from './BarcodeConflict';
import { CLASSES, MEDICINES, type Medicine } from './catalog';
import { DuplicateWarning, type DuplicateMatch } from './DuplicateWarning';
import { IngredientRows } from './IngredientRows';
import { MedicineFields, MedicineLists } from './MedicineFields';
import { emptyMedicine, ingredientBody, medicineBody, newMedicineSchema, SERVER_NAMES, type IngredientValues } from './medicineForm';

/** Adds a medicine with its composition, price and first barcode (US-03-04). */
export function NewMedicinePage() {
  const { t } = useTranslation('catalog');
  return (
    <>
      <PageHeader title={t('new')} />
      <MedicineLists>{(lists) => <NewMedicineForm lists={lists} />}</MedicineLists>
    </>
  );
}

function NewMedicineForm({ lists }: Pick<Parameters<typeof MedicineFields>[0], 'lists'>) {
  const { t } = useTranslation('catalog');
  const navigate = useNavigate();
  const queries = useQueryClient();
  const canClassify = useCan('catalog.medicines.classify');
  const [matches, setMatches] = useState<DuplicateMatch[]>([]);
  const confirmDuplicate = useRef(false);

  const { field, register, errorOf, onSubmit, failure, busy, form } = useApiForm(
    newMedicineSchema,
    { ...emptyMedicine, prescriptionClass: 'PrescriptionOnly', ingredients: [], packPrice: '', baseUnitPrice: '', barcode: '', barcodeFormat: 'Gtin' },
    async ({ ingredients, packPrice, baseUnitPrice, barcode, barcodeFormat, prescriptionClass, ...medicine }) => {
      const body = {
        ...medicineBody(medicine),
        prescriptionClass,
        ingredients: ingredientBody({ ingredients }),
        price: { packPrice, baseUnitPrice: medicine.allowSplitPack ? orNull(baseUnitPrice) : null },
        barcodes: barcode.trim() ? [{ code: barcode, format: barcodeFormat }] : [],
        confirmDuplicate: confirmDuplicate.current,
      };
      confirmDuplicate.current = false; // a confirmation is for one attempt only
      setMatches([]);
      try {
        const created = await apiFetch<Medicine>('/catalog/medicines', { method: 'POST', body });
        void queries.invalidateQueries({ queryKey: MEDICINES });
        await navigate(`/catalog/medicines/${created.id}`, { state: { message: 'created' } });
      } catch (error) {
        if (!hasCode(error, 'CATALOG.POSSIBLE_DUPLICATE')) throw error;
        setMatches(error.extensions.matches as DuplicateMatch[]);
      }
    },
    SERVER_NAMES,
  );
  const [manufacturer, allowSplitPack] = useWatch({ control: form.control, name: ['manufacturer', 'allowSplitPack'] });

  return (
    <form onSubmit={onSubmit} noValidate className="max-w-4xl">
      <UnsavedForm unsaved={form.formState.isDirty && !busy} />
      <MedicineFields field={field} register={register} lists={lists} manufacturer={manufacturer} onManufacturer={(choice) => form.setValue('manufacturer', choice, { shouldDirty: true })} />
      <Section title={t('sections.composition')}>
        <IngredientRows control={form.control as unknown as Control<IngredientValues>} field={field} errorOf={errorOf} />
      </Section>
      <Section title={t('sections.saleDetails')}>
        <div className="grid items-start gap-4 sm:grid-cols-2">
          {canClassify ? (
            <SelectField label={t('class')} {...field('prescriptionClass')}>
              {CLASSES.map((c) => (
                <option key={c} value={c}>
                  {t(`classes.${c}`)}
                </option>
              ))}
            </SelectField>
          ) : (
            <p className="text-muted sm:col-span-2">{t('classifiedLater')}</p>
          )}
          <TextField label={t('packPriceInput')} dir="ltr" inputMode="decimal" {...field('packPrice')} />
          {allowSplitPack && <TextField label={t('unitPriceInput')} hint={t('unitPriceHint')} dir="ltr" inputMode="decimal" {...field('baseUnitPrice')} />}
          <TextField label={t('barcodeInput')} hint={t('barcodeHint')} dir="ltr" maxLength={32} {...field('barcode')} />
          <SelectField label={t('barcodeFormat')} {...field('barcodeFormat')}>
            <option value="Gtin">{t('formats.Gtin')}</option>
            <option value="Internal">{t('formats.Internal')}</option>
          </SelectField>
        </div>
      </Section>
      <div className="space-y-4">
        <ErrorAlert error={failure} />
        <BarcodeConflict error={failure} />
        {matches.length > 0 && (
          <DuplicateWarning
            matches={matches}
            onConfirm={() => {
              confirmDuplicate.current = true;
              void onSubmit();
            }}
          />
        )}
        <div className="flex flex-wrap gap-3">
          <Button type="submit" busy={busy}>
            {t('create')}
          </Button>
          <ButtonLink to="/catalog/medicines" variant="secondary">
            {t('common:cancel')}
          </ButtonLink>
        </div>
      </div>
    </form>
  );
}
