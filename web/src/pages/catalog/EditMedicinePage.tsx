import { useQueryClient } from '@tanstack/react-query';
import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { usePreferences } from '../../stores/preferences';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { UnsavedForm } from '../../ui/UnsavedWarning';
import { MEDICINES, type Medicine } from './catalog';
import { MedicineFields, MedicineLists } from './MedicineFields';
import { medicineBody, medicineSchema, medicineValues, SERVER_NAMES } from './medicineForm';

/** Edits the data of a medicine. Composition, prices, barcodes and classification are changed on its own page. */
export function EditMedicinePage() {
  const { t } = useTranslation('catalog');
  const { medicineId } = useParams() as { medicineId: string };
  const { query, version, reload } = useRecord<Medicine>([...MEDICINES, 'edit', medicineId], `/catalog/medicines/${medicineId}`);
  return (
    <>
      <PageHeader title={t('edit')} />
      <QueryView query={query}>
        {(record) => <MedicineLists>{(lists) => <EditMedicineForm key={version} record={record} lists={lists} onReload={reload} />}</MedicineLists>}
      </QueryView>
    </>
  );
}

interface Props extends Pick<Parameters<typeof MedicineFields>[0], 'lists'> {
  record: Versioned<Medicine>;
  onReload: () => unknown;
}

function EditMedicineForm({ record: { data, etag }, lists, onReload }: Props) {
  const { t } = useTranslation('catalog');
  const navigate = useNavigate();
  const queries = useQueryClient();
  const { primary } = useMedicineNames()(data);
  const page = `/catalog/medicines/${data.id}`;
  const { field, register, onSubmit, failure, busy, form } = useApiForm(
    medicineSchema,
    medicineValues(data, usePreferences((s) => s.language)),
    async (values) => {
      await apiFetch(`/catalog/medicines/${data.id}`, { method: 'PUT', body: medicineBody(values), ifMatch: etag ?? undefined });
      await navigate(page, { state: { message: 'saved' } });
      void queries.invalidateQueries({ queryKey: MEDICINES });
    },
    SERVER_NAMES,
  );
  const manufacturer = useWatch({ control: form.control, name: 'manufacturer' });
  return (
    <form onSubmit={onSubmit} noValidate className="max-w-4xl">
      <UnsavedForm unsaved={form.formState.isDirty && !busy} />
      <p className="mb-6 text-lg">
        <bdi>{primary}</bdi>
      </p>
      <MedicineFields field={field} register={register} lists={lists} current={data} manufacturer={manufacturer} onManufacturer={(choice) => form.setValue('manufacturer', choice, { shouldDirty: true })} />
      <div className="space-y-4">
        <ErrorAlert error={failure} onReload={onReload} />
        <div className="flex flex-wrap gap-3">
          <Button type="submit" busy={busy}>
            {t('common:save')}
          </Button>
          <ButtonLink to={page} variant="secondary">
            {t('common:cancel')}
          </ButtonLink>
        </div>
      </div>
    </form>
  );
}
