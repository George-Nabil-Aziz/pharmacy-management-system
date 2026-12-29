import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useCan } from '../../auth/session';
import { requiredText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { patientIsPrescribed, type Cart } from '../../stores/cart';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Combobox } from '../../ui/Combobox';
import { TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { DuplicateWarning } from '../patients/Duplicates';
import { nameInChoice, patientChoices, type Patient } from '../patients/patients';
import { useNewPatient } from '../patients/useNewPatient';

interface Props {
  cart: Cart;
  disabled: boolean;
  onChange: (patient: Cart['patient']) => void;
}

/** Links a patient to the sale, or none: a sale never needs one (US-07-06, US-06-25). */
export function PatientPanel({ cart, disabled, onChange }: Props) {
  const { t } = useTranslation('pos');
  const [canFind, canAdd] = [useCan('patients.profiles.read'), useCan('patients.profiles.manage')];
  const [adding, setAdding] = useState(false);
  const { id, name } = cart.patient ?? { id: '', name: '' };
  const loaded = useQuery({ queryKey: ['org', 'patients', 'name', id], queryFn: () => patientChoices.load(id), enabled: canFind && id !== '' && name === '', gcTime: 0 });
  if (!canFind && !cart.patient) return null;
  const fixed = patientIsPrescribed(cart);
  return (
    <section aria-label={t('patient.title')} className="space-y-2 rounded-md border border-line bg-surface p-4">
      {cart.patient ? (
        <>
          <p className="text-sm text-muted">{t('patient.title')}</p>
          <p className="font-semibold">
            <bdi>{name || loaded.data}</bdi>
          </p>
          {cart.patient.merged && <Alert tone="warning">{t('patient.merged')}</Alert>}
          {fixed ? (
            <p className="text-sm text-muted">{t('patient.ofPrescription')}</p>
          ) : (
            <Button variant="quiet" className="px-2! py-0.5! text-sm" disabled={disabled} onClick={() => onChange(null)}>
              {t('patient.remove')}
            </Button>
          )}
        </>
      ) : (
        !disabled && (
          <>
            <Combobox label={t('patient.find')} hint={t('patient.hint')} value={null} onChange={(choice) => choice && onChange({ id: choice.id, name: nameInChoice(choice) })} {...patientChoices} />
            {canAdd && (
              <Button variant="quiet" className="px-2! py-0.5! text-sm" onClick={() => setAdding(true)}>
                {t('patient.add')}
              </Button>
            )}
          </>
        )
      )}
      {adding && (
        <NewPatientDialog
          onClose={() => setAdding(false)}
          onAdded={(patient) => {
            onChange({ id: patient.id, name: patient.fullName });
            setAdding(false);
          }}
        />
      )}
    </section>
  );
}

const schema = z.object({ fullName: requiredText, mobilePhone: requiredText });

/** Name and phone are enough at the counter (FR-07-022); the rest can be added later. */
function NewPatientDialog({ onAdded, onClose }: { onAdded: (patient: Pick<Patient, 'id' | 'fullName'>) => void; onClose: () => void }) {
  const { t } = useTranslation(['patients', 'pos']);
  const { create, confirm } = useNewPatient();
  const { field, onSubmit, failure, busy } = useApiForm(schema, { fullName: '', mobilePhone: '' }, async (values) => onAdded(await create(values)));
  return (
    <FormDialog title={t('pos:patient.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('create')}>
      <DuplicateWarning
        failure={failure}
        busy={busy}
        onConfirm={() => {
          confirm();
          void onSubmit();
        }}
        action={(candidate) =>
          candidate.status === 'Active' && (
            <Button variant="secondary" onClick={() => onAdded(candidate)}>
              {t('duplicates.use')}
            </Button>
          )
        }
      />
      <TextField label={t('fullName')} dir="auto" autoComplete="off" maxLength={150} data-autofocus {...field('fullName')} />
      <TextField label={t('mobilePhone')} hint={t('phoneHint')} type="tel" dir="ltr" autoComplete="off" {...field('mobilePhone')} />
    </FormDialog>
  );
}
