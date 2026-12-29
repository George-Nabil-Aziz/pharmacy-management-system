import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Page } from '../../ui/DataTable';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { useMedicalData } from '../patients/useMedicalData';
import type { PrescriptionListItem } from './prescriptions';
import { PrescriptionTable } from './PrescriptionTable';

/** The prescriptions of a patient in the branches of the user (US-07-11, US-08-09-AC4). The server records every reading. */
export function PatientPrescriptions({ patientId }: { patientId: string }) {
  const { t } = useTranslation('prescriptions');
  const [number, setNumber] = useState(1);
  const prescriptions = useMedicalData<Page<PrescriptionListItem>>(patientId, 'prescriptions', { page: number, pageSize: 10 });
  return (
    <Section title={t('title')}>
      <QueryView query={prescriptions}>{(page) => <PrescriptionTable page={page} onPage={setNumber} showPatient={false} />}</QueryView>
    </Section>
  );
}
