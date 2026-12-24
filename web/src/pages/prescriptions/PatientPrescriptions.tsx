import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import type { Page } from '../../ui/DataTable';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { PATIENTS } from '../patients/patients';
import type { PrescriptionListItem } from './prescriptions';
import { PrescriptionTable } from './PrescriptionTable';

/** The prescriptions of a patient in the branches of the user (US-08-09-AC4). */
export function PatientPrescriptions({ patientId }: { patientId: string }) {
  const { t } = useTranslation('prescriptions');
  const [number, setNumber] = useState(1);
  const prescriptions = useQuery({
    queryKey: [...PATIENTS, 'prescriptions', patientId, number],
    queryFn: () => apiFetch<Page<PrescriptionListItem>>(withQuery(`/patients/${patientId}/prescriptions`, { page: number, pageSize: 10 })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <Section title={t('title')}>
      <QueryView query={prescriptions}>{(page) => <PrescriptionTable page={page} onPage={setNumber} showPatient={false} />}</QueryView>
    </Section>
  );
}
