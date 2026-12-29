import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useFieldArray, useWatch, type Control } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { apiFetchWithEtag } from '../../api/client';
import { dayIn } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { useErrorText } from '../../ui/useErrorText';
import { HeaderFields } from './HeaderFields';
import { ItemFields, type ItemFieldsProps } from './ItemFields';
import { PrescriberFields } from './PrescriberFields';
import { prescriberValues } from './prescribers';
import { emptyItem, itemBody, MAX_ITEMS, newPrescriptionSchema, refillsBody, SERVER_NAMES, type HeaderForm, type ItemsForm } from './prescriptionForm';
import { prescriptionKey, prescriptionsPage, prescriptionsPath, type Prescription } from './prescriptions';

/** Registers a prescription as a draft (US-08-03, US-08-04). Pictures are added to it on its page. */
export function NewPrescriptionPage() {
  const { t } = useTranslation('prescriptions');
  const { branchId } = useParams() as { branchId: string };
  const navigate = useNavigate();
  const queries = useQueryClient();
  const { timeZone } = useFormatSettings();
  const validityDays = useOrganizationSetting('PrescriptionValidityDays', 30);
  const refills = useOrganizationSetting('AllowPrescriptionRefills', false);
  const idempotencyKey = useIdempotencyKey();
  const unsaved = useRef(false);
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    newPrescriptionSchema(timeZone, validityDays),
    { patient: null, prescriberKind: 'known', prescriber: null, newPrescriber: prescriberValues(), prescriptionDate: dayIn(timeZone), notes: '', refillsAllowed: '0', items: [emptyItem] },
    async (v) => {
      const isNew = v.prescriberKind === 'new';
      const body = {
        patientId: v.patient?.id ?? null,
        prescriberId: isNew ? null : v.prescriber?.id,
        prescriber: isNew ? v.newPrescriber : null,
        prescriptionDate: v.prescriptionDate,
        notes: v.notes,
        ...refillsBody(refills, v.refillsAllowed),
        items: v.items.map(itemBody),
      };
      const created = await apiFetchWithEtag<Prescription>(prescriptionsPath(branchId), { method: 'POST', body, idempotencyKey: idempotencyKey(body) });
      queries.setQueryData(prescriptionKey(branchId, created.data.id), created); // its page need not read it again, which would be logged again
      unsaved.current = false;
      await navigate(`${prescriptionsPage(branchId)}/${created.data.id}`, { state: { message: 'created' } });
    },
    SERVER_NAMES,
  );
  const { isDirty } = form.formState;
  useEffect(() => {
    unsaved.current = isDirty;
  }, [isDirty]);
  const prescriberKind = useWatch({ control: form.control, name: 'prescriberKind' });
  return (
    <>
      <PageHeader title={t('new')} />
      <UnsavedWarning unsaved={unsaved} />
      <form onSubmit={onSubmit} noValidate className="max-w-5xl">
        <Section title={t('details')}>
          <HeaderFields
            control={form.control as unknown as Control<HeaderForm>}
            field={field}
            errorOf={errorOf}
            validityDays={validityDays}
            newPrescriber={
              prescriberKind === 'new' && (
                <fieldset className="grid items-start gap-4 rounded-md border border-line p-4 sm:col-span-2 sm:grid-cols-2">
                  <legend className="px-1 text-sm text-muted">{t('prescriberKinds.new')}</legend>
                  <PrescriberFields field={(name) => field(`newPrescriber.${name}`)} />
                </fieldset>
              )
            }
          >
            <SelectField label={t('prescriberKind')} {...field('prescriberKind')}>
              <option value="known">{t('prescriberKinds.known')}</option>
              <option value="new">{t('prescriberKinds.new')}</option>
            </SelectField>
          </HeaderFields>
        </Section>
        <Section title={t('items')}>
          <ItemRows control={form.control as unknown as Control<ItemsForm>} field={field} errorOf={errorOf} />
        </Section>
        <div className="space-y-4">
          <ErrorAlert error={failure} />
          <div className="flex flex-wrap gap-3">
            <Button type="submit" busy={busy}>
              {t('create')}
            </Button>
            <ButtonLink to={prescriptionsPage(branchId)} variant="secondary">
              {t('common:cancel')}
            </ButtonLink>
          </div>
        </div>
      </form>
    </>
  );
}

function ItemRows(props: ItemFieldsProps) {
  const { t } = useTranslation('prescriptions');
  const errorText = useErrorText();
  const { fields, append, remove } = useFieldArray({ control: props.control, name: 'items' });
  const error = props.errorOf('items');
  return (
    <div className="space-y-4">
      {fields.length === 0 && <p className="text-muted">{t('item.addLater')}</p>}
      {fields.map((row, i) => (
        <fieldset key={row.id} className="space-y-3 rounded-md border border-line bg-surface p-4">
          <legend className="px-1 text-sm text-muted">{t('item.number', { number: i + 1 })}</legend>
          <ItemFields {...props} index={i} />
          <Button variant="quiet" aria-label={t('item.removeNumber', { number: i + 1 })} onClick={() => remove(i)}>
            {t('item.remove')}
          </Button>
        </fieldset>
      ))}
      {error && (
        <p role="alert" className="text-sm text-danger">
          {errorText(error)}
        </p>
      )}
      <Button variant="secondary" disabled={fields.length >= MAX_ITEMS} onClick={() => append(emptyItem)}>
        {t('item.add')}
      </Button>
    </div>
  );
}
