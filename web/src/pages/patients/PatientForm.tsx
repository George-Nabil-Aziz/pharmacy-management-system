import { useEffect, useRef } from 'react';
import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useNavigate, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { dayIn } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { CheckboxField, SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { DuplicateWarning } from './Duplicates';
import { BIRTH_KINDS, patientBody, PATIENTS, patientSchema, patientValues, type Patient } from './patients';
import { useNewPatient } from './useNewPatient';

export function NewPatientPage() {
  const { t } = useTranslation('patients');
  return (
    <>
      <PageHeader title={t('new')} />
      <PatientForm />
    </>
  );
}

export function EditPatientPage() {
  const { t } = useTranslation('patients');
  const { patientId } = useParams() as { patientId: string };
  const { query, version, reload } = useRecord<Patient>([...PATIENTS, 'edit', patientId], `/patients/${patientId}`);
  return (
    <>
      <PageHeader title={t('edit')} />
      <QueryView query={query}>{(record) => (record.data.mergedInto ? <Navigate to={`/patients/${record.data.mergedInto.id}`} replace state={{ message: 'openedMerged' }} /> : <PatientForm key={version} record={record} onReload={reload} />)}</QueryView>
    </>
  );
}

/** Creates a patient, or edits `record` (US-07-01). */
function PatientForm({ record, onReload }: { record?: Versioned<Patient>; onReload?: () => unknown }) {
  const { t } = useTranslation('patients');
  const { timeZone } = useFormatSettings();
  const collectsNationalId = useOrganizationSetting('CollectNationalId', false);
  const recorded = record?.data.nationalIdMasked;
  const navigate = useNavigate();
  const unsaved = useRef(false);
  const { create, confirm } = useNewPatient();
  const { field, onSubmit, failure, busy, form } = useApiForm(patientSchema, patientValues(record?.data), async (values) => {
    const { id } = record ? await apiFetch<Patient>(`/patients/${record.data.id}`, { method: 'PUT', body: patientBody(values), ifMatch: record.etag ?? undefined }) : await create(patientBody(values));
    unsaved.current = false;
    await navigate(`/patients/${id}`, { state: { message: record ? 'saved' : 'created' } });
  });
  const { isDirty } = form.formState;
  useEffect(() => {
    unsaved.current = isDirty;
  }, [isDirty]);
  const birthKind = useWatch({ control: form.control, name: 'birthKind' });
  const removeNationalId = useWatch({ control: form.control, name: 'removeNationalId' });
  // A wrong value in a field that is no longer shown could not be corrected.
  useEffect(() => {
    if (birthKind !== 'date') form.resetField('dateOfBirth');
    if (birthKind !== 'year') form.resetField('birthYear');
    if (birthKind !== 'age') form.resetField('approximateAgeYears');
  }, [birthKind, form]);
  return (
    <form onSubmit={onSubmit} noValidate className="max-w-4xl space-y-4">
      <UnsavedWarning unsaved={unsaved} />
      <ErrorAlert error={failure} onReload={onReload} />
      <DuplicateWarning
        failure={failure}
        busy={busy}
        onConfirm={() => {
          confirm();
          void onSubmit();
        }}
        action={(candidate) => (
          <Link to={`/patients/${candidate.id}`} className="text-accent underline">
            {t('duplicates.open')}
          </Link>
        )}
      />
      <div className="grid items-start gap-4 sm:grid-cols-2">
        <TextField label={t('fullName')} dir="auto" autoComplete="off" maxLength={150} {...field('fullName')} />
        <TextField label={t('mobilePhone')} hint={t('phoneHint')} type="tel" dir="ltr" autoComplete="off" {...field('mobilePhone')} />
        <SelectField label={t('birth')} {...field('birthKind')}>
          {BIRTH_KINDS.map((kind) => (
            <option key={kind} value={kind}>
              {t(`birthKinds.${kind}`)}
            </option>
          ))}
        </SelectField>
        {birthKind === 'none' && <div className="hidden sm:block" />}
        {birthKind === 'date' && <TextField label={t('dateOfBirth')} type="date" max={dayIn(timeZone)} {...field('dateOfBirth')} />}
        {birthKind === 'year' && <TextField label={t('birthYear')} dir="ltr" inputMode="numeric" maxLength={4} {...field('birthYear')} />}
        {birthKind === 'age' && <TextField label={t('approximateAge')} dir="ltr" inputMode="numeric" maxLength={3} {...field('approximateAgeYears')} />}
        <SelectField label={t('gender')} {...field('gender')}>
          <option value="">{t('notRecorded')}</option>
          <option value="Male">{t('genders.Male')}</option>
          <option value="Female">{t('genders.Female')}</option>
        </SelectField>
        <TextField label={t('email')} type="email" dir="ltr" autoComplete="off" maxLength={254} {...field('email')} />
        <TextField label={t('addressLine')} autoComplete="off" maxLength={250} {...field('addressLine')} />
        {collectsNationalId && (
          <div className="space-y-2">
            {!removeNationalId && (
              <TextField
                label={t('nationalId')}
                hint={recorded ? t('nationalIdKeep', { number: `\u2066${recorded}\u2069` }) : t('nationalIdHint')}
                dir="ltr"
                inputMode="numeric"
                autoComplete="off"
                {...field('nationalId')}
              />
            )}
            {recorded && <CheckboxField label={t('nationalIdRemove')} {...form.register('removeNationalId')} />}
          </div>
        )}
      </div>
      <div className="flex flex-wrap gap-3">
        <Button type="submit" busy={busy}>
          {t(record ? 'common:save' : 'create')}
        </Button>
        <ButtonLink to={record ? `/patients/${record.data.id}` : '/patients'} variant="secondary">
          {t('common:cancel')}
        </ButtonLink>
      </div>
    </form>
  );
}
