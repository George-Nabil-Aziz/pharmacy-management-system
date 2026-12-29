import { useTranslation } from 'react-i18next';
import { formatDate } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { PersonDetails } from './patients';

/** The details of a person as text, one after the other, to compare two files. Null when one is not recorded. */
export function usePersonDetails() {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const ltr = 'ltr' as const;
  return (p: PersonDetails): { field: string; label: string; value: string | null; dir?: 'ltr' }[] => [
    { field: 'fullName', label: t('fullName'), value: p.fullName },
    { field: 'patientCode', label: t('patientCode'), value: p.patientCode, dir: ltr },
    { field: 'mobilePhone', label: t('mobilePhone'), value: p.mobilePhone, dir: ltr },
    { field: 'birth', label: t('birth'), value: p.dateOfBirth ? formatDate(p.dateOfBirth, format) : p.birthYear ? t('yearOnly', { year: String(p.birthYear) }) : null },
    { field: 'gender', label: t('gender'), value: p.gender && t(`genders.${p.gender}`) },
    { field: 'email', label: t('email'), value: p.email, dir: ltr },
    { field: 'addressLine', label: t('addressLine'), value: p.addressLine },
    ...(p.nationalIdMasked ? [{ field: 'nationalIdMasked', label: t('nationalId'), value: p.nationalIdMasked, dir: ltr }] : []),
  ];
}
