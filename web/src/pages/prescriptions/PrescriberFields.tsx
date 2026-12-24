import type { UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { TextField } from '../../ui/Field';
import type { PrescriberValues } from './prescribers';

export function PrescriberFields({ field }: { field: (name: keyof PrescriberValues) => UseFormRegisterReturn & { error?: string } }) {
  const { t } = useTranslation('prescriptions');
  return (
    <>
      <TextField label={t('prescribers.fullName')} dir="auto" autoComplete="off" maxLength={150} {...field('fullName')} />
      <TextField label={t('prescribers.specialty')} dir="auto" autoComplete="off" maxLength={100} {...field('specialty')} />
      <TextField label={t('prescribers.clinicName')} dir="auto" autoComplete="off" maxLength={150} {...field('clinicName')} />
      <TextField label={t('prescribers.phone')} type="tel" dir="ltr" autoComplete="off" maxLength={30} {...field('phone')} />
      <TextField label={t('prescribers.licenseNumber')} hint={t('prescribers.licenseUnverified')} dir="ltr" autoComplete="off" maxLength={50} {...field('licenseNumber')} />
    </>
  );
}
