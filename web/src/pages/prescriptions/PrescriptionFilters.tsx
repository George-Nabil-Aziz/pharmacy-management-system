import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Combobox } from '../../ui/Combobox';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { patientChoices, PATIENTS, type Patient } from '../patients/patients';
import { prescriberChoices } from './prescribers';
import { STATUSES } from './prescriptions';

const SORTS = ['prescriptionDate', '-createdAt', 'createdAt', 'number'];
const MORE = ['patientId', 'prescriberId', 'dateFrom', 'dateTo', 'createdFrom', 'createdTo'];

/** Filters of the prescription list, kept in the address. Of a patient the address holds only the id. */
export function PrescriptionFilters() {
  const { t } = useTranslation('prescriptions');
  const { get, set } = useUrlFilters();
  const canSearchPatients = useCan('patients.profiles.read');
  const prescriberId = get('prescriberId');
  return (
    <div role="search" className="mb-4 space-y-4">
      <div className="grid items-end gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SearchField label={t('filters.number')} value={get('number')} onSearch={(number) => set({ number })} />
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        <SelectField label={t('filters.hasRemaining')} value={get('hasRemaining')} onChange={(e) => set({ hasRemaining: e.target.value })}>
          <option value="">{t('common:all')}</option>
          <option value="true">{t('filters.remaining')}</option>
          <option value="false">{t('filters.nothingRemaining')}</option>
        </SelectField>
        <SelectField label={t('filters.sort')} value={get('sort')} onChange={(e) => set({ sort: e.target.value })}>
          <option value="">{t('filters.sorts.-prescriptionDate')}</option>
          {SORTS.map((s) => (
            <option key={s} value={s}>
              {t(`filters.sorts.${s}`)}
            </option>
          ))}
        </SelectField>
      </div>
      <details open={MORE.some((name) => get(name) !== '') || undefined}>
        <summary className="w-fit cursor-pointer rounded-md px-1 text-accent">{t('filters.more')}</summary>
        <div className="mt-3 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {canSearchPatients && <PatientFilter />}
          <Combobox
            label={t('prescriber')}
            value={prescriberId ? { id: prescriberId, label: get('prescriberName') } : null}
            onChange={(choice) => set({ prescriberId: choice?.id ?? '', prescriberName: choice?.label ?? '' })}
            {...prescriberChoices}
          />
          <DateRange from="dateFrom" to="dateTo" />
          <DateRange from="createdFrom" to="createdTo" />
        </div>
      </details>
    </div>
  );
}

function DateRange({ from, to }: { from: string; to: string }) {
  const { t } = useTranslation('prescriptions');
  const { get, set } = useUrlFilters();
  return (
    <div className="grid grid-cols-2 gap-2 sm:col-span-2 lg:col-span-1 lg:grid-cols-1">
      <TextField label={t(`filters.${from}`)} type="date" max={get(to)} value={get(from)} onChange={(e) => set({ [from]: e.target.value })} />
      <TextField label={t(`filters.${to}`)} type="date" min={get(from)} value={get(to)} onChange={(e) => set({ [to]: e.target.value })} />
    </div>
  );
}

/** The name of the patient is read again for a page opened from a link. */
function PatientFilter() {
  const { t } = useTranslation('prescriptions');
  const { get, set } = useUrlFilters();
  const id = get('patientId');
  const chosen = useQuery({ queryKey: [...PATIENTS, 'name', id], queryFn: async () => (await apiFetch<Patient>(`/patients/${id}`)).fullName, enabled: id !== '' });
  return <Combobox label={t('patient')} value={id && chosen.data ? { id, label: chosen.data } : null} onChange={(choice) => set({ patientId: choice?.id ?? '' })} {...patientChoices} />;
}
