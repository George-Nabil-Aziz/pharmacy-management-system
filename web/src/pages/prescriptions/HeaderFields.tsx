import type { ReactNode } from 'react';
import { Controller, type Control, type UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useCan } from '../../auth/session';
import { dayIn } from '../../lib/format';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { Combobox } from '../../ui/Combobox';
import { TextAreaField, TextField } from '../../ui/Field';
import { NewTabLink } from '../catalog/NewTabLink';
import { patientChoices } from '../patients/patients';
import { prescriberChoices } from './prescribers';
import type { HeaderForm } from './prescriptionForm';

type Name = keyof HeaderForm;

interface Props {
  control: Control<HeaderForm>;
  /** Both from useApiForm. */
  field: (name: Name) => UseFormRegisterReturn & { error?: string };
  errorOf: (name: Name) => string | undefined;
  validityDays: number;
  /** Shown instead of the choice of a known prescriber. */
  newPrescriber?: ReactNode;
  /** Shown before the prescriber. */
  children?: ReactNode;
}

/** Patient, prescriber, date and notes of a prescription (US-08-03). */
export function HeaderFields({ control, field, errorOf, validityDays, newPrescriber, children }: Props) {
  const { t } = useTranslation('prescriptions');
  const { timeZone } = useFormatSettings();
  const refills = useOrganizationSetting('AllowPrescriptionRefills', false);
  const canAddPatients = useCan('patients.profiles.manage');
  return (
    <div className="grid items-start gap-4 sm:grid-cols-2">
      <div>
        <Controller
          control={control}
          name="patient"
          render={({ field: f }) => <Combobox ref={f.ref} label={t('patientOptional')} hint={t('patientHint')} error={errorOf('patient')} value={f.value} onChange={f.onChange} {...patientChoices} />}
        />
        {canAddPatients && (
          <p className="mt-1 text-sm">
            <NewTabLink to="/patients/new">{t('addPatient')}</NewTabLink>
          </p>
        )}
      </div>
      <TextField label={t('prescriptionDate')} hint={t('dateHint', { days: validityDays })} type="date" min={dayIn(timeZone, -validityDays)} max={dayIn(timeZone)} {...field('prescriptionDate')} />
      {children}
      {newPrescriber || (
        <Controller
          control={control}
          name="prescriber"
          render={({ field: f }) => <Combobox ref={f.ref} label={t('prescriber')} hint={t('prescriberHint')} error={errorOf('prescriber')} value={f.value} onChange={f.onChange} {...prescriberChoices} />}
        />
      )}
      {refills && <TextField label={t('refills.allowed')} hint={t('refills.allowedHint')} dir="ltr" inputMode="numeric" maxLength={2} {...field('refillsAllowed')} />}
      <div className="sm:col-span-2">
        <TextAreaField label={t('notes')} dir="auto" maxLength={1000} {...field('notes')} />
      </div>
    </div>
  );
}
