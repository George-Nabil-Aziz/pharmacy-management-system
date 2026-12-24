import type { UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { SelectField, TextField } from '../../ui/Field';
import { GOVERNORATES, type ContactField } from './profile';

/** Name, address and contact inputs; `field` comes from useApiForm. */
export function ContactFields({ field }: { field: (name: ContactField) => UseFormRegisterReturn & { error?: string } }) {
  const { t } = useTranslation('organization');
  return (
    <>
      <TextField label={t('nameAr')} dir="rtl" {...field('nameAr')} />
      <TextField label={t('nameEn')} dir="ltr" {...field('nameEn')} />
      <SelectField label={t('governorate')} {...field('governorate')}>
        <option value="">{t('choose')}</option>
        {GOVERNORATES.map((g) => (
          <option key={g} value={g}>
            {t(`governorates.${g}`)}
          </option>
        ))}
      </SelectField>
      <TextField label={t('city')} {...field('city')} />
      <TextField label={t('addressLine')} {...field('addressLine')} />
      <TextField label={t('phone')} hint={t('phoneHint')} type="tel" dir="ltr" {...field('phone')} />
      <TextField label={t('email')} type="email" dir="ltr" {...field('email')} />
    </>
  );
}
