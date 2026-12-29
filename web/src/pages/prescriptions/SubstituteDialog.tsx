import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Controller, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { wholeText } from '../../lib/fields';
import { formatNumber } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Combobox } from '../../ui/Combobox';
import { CheckboxField, SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { useErrorText } from '../../ui/useErrorText';
import { MEDICINES } from '../catalog/catalog';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { SUBSTITUTION_REASONS, type Prescription, type PrescriptionItem } from './prescriptions';
import { medicineText, useItemName } from './useItemName';

const REASON_TEXT = 'PRESCRIPTIONS.SUBSTITUTION_REASON_REQUIRED';
const always = { when: () => true };

const schema = (consentRequired: boolean) =>
  z
    .object({
      medicine: z.object({ id: z.string(), label: z.string() }).nullable(),
      quantity: wholeText(1, 9999, 'PRESCRIPTIONS.QUANTITY_INVALID').refine((v) => v !== '', 'COMMON.REQUIRED'),
      reason: z.enum(['', ...SUBSTITUTION_REASONS]).refine((v) => v !== '', 'COMMON.REQUIRED'),
      reasonText: z.string().trim(),
      consent: z.boolean(),
    })
    .refine((v) => v.medicine !== null, { path: ['medicine'], message: 'COMMON.REQUIRED', ...always })
    .refine((v) => (v.reasonText === '' ? v.reason !== 'Other' : v.reasonText.length >= 5), { path: ['reasonText'], message: REASON_TEXT, ...always })
    .refine((v) => v.consent || !consentRequired, { path: ['consent'], message: 'PRESCRIPTIONS.CONSENT_REQUIRED', ...always });

const SERVER_NAMES = { substituteMedicineId: 'medicine', substituteQuantityBaseUnits: 'quantity', patientConsentObtained: 'consent' };

interface Props {
  path: string;
  record: Versioned<Prescription>;
  item: PrescriptionItem;
  onSaved: () => Promise<unknown>;
  onReload: () => unknown;
  onClose: () => void;
}

/** The pharmacist gives another medicine for what remains of an item (US-08-16). The system knows no equivalence: medicine and quantity are their decision. */
export function SubstituteDialog({ path, record, item, onSaved, onReload, onClose }: Props) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const names = useMedicineNames();
  const itemName = useItemName()(item);
  const medicines = useMedicineChoices();
  const consentRequired = useOrganizationSetting('RequireConsentForSubstitution', true);
  const [{ etag }] = useState(record);
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    schema(consentRequired),
    { medicine: null, quantity: '', reason: '', reasonText: '', consent: false },
    async (v) => {
      const body = { substituteMedicineId: v.medicine?.id, substituteQuantityBaseUnits: Number(v.quantity), reason: v.reason, reasonText: v.reasonText || null, patientConsentObtained: v.consent };
      await apiFetch(`${path}/items/${item.id}/substitutions`, { method: 'POST', body, ifMatch: etag ?? undefined });
      await onSaved();
    },
    SERVER_NAMES,
  );
  const listed = useQuery({
    queryKey: [...MEDICINES, 'alternatives', item.medicineId, 'ids'],
    queryFn: async () => (await apiFetch<{ items: { medicine: { id: string } }[] }>(`/catalog/medicines/${item.medicineId}/alternatives`)).items.map((a) => a.medicine.id),
  });
  const [chosen, reason] = useWatch({ control: form.control, name: ['medicine', 'reason'] });
  const active = item.substitutions.find((s) => s.isActive);
  return (
    <FormDialog title={t('substitution.recordOf', { name: itemName })} submitLabel={t('substitution.save')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      {active && <Alert tone="warning">{t('substitution.replaces', { name: medicineText(active, names) })}</Alert>}
      <Controller
        control={form.control}
        name="medicine"
        render={({ field: f }) => <Combobox ref={f.ref} label={t('substitution.medicine')} hint={t('item.medicineHint')} error={errorOf('medicine')} value={f.value} onChange={f.onChange} {...medicines} />}
      />
      {chosen && listed.data && <Alert tone={listed.data.includes(chosen.id) ? 'info' : 'warning'}>{t(listed.data.includes(chosen.id) ? 'substitution.listed' : 'substitution.notListed')}</Alert>}
      <TextField label={t('substitution.quantity')} hint={t('substitution.quantityHint', { number: formatNumber(item.availableQuantityBaseUnits ?? 0, format) })} dir="ltr" inputMode="numeric" maxLength={4} {...field('quantity')} />
      <SelectField label={t('substitution.reason')} {...field('reason')}>
        <option value="" />
        {SUBSTITUTION_REASONS.map((r) => (
          <option key={r} value={r}>
            {t(`substitution.reasons.${r}`)}
          </option>
        ))}
      </SelectField>
      <TextField label={t(reason === 'Other' ? 'substitution.text' : 'substitution.textOptional')} dir="auto" maxLength={500} {...field('reasonText')} />
      <div>
        <CheckboxField label={t('substitution.consent')} {...form.register('consent')} aria-invalid={errorOf('consent') ? true : undefined} />
        {errorOf('consent') && (
          <p role="alert" className="text-sm text-danger">
            {errorText(errorOf('consent'))}
          </p>
        )}
      </div>
    </FormDialog>
  );
}

/** What is given instead of the medicine of an item, and who decided it. */
export function ActiveSubstitution({ item }: { item: PrescriptionItem }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const s = item.substitutions.find((o) => o.isActive);
  if (!s) return null;
  return (
    <div className="mt-2 border-s-2 border-accent ps-2 text-sm">
      <p>
        {t('substitution.active')} <bdi className="font-semibold">{medicineText(s, names)}</bdi>
      </p>
      <p>{t('substitution.given', { given: formatNumber(s.dispensedQuantityBaseUnits, format), quantity: formatNumber(s.substituteQuantityBaseUnits, format) })}</p>
      <p className="text-muted">
        {t('substitution.approvedBy', { name: s.approvedByName })} {t(`substitution.reasons.${s.reason}`)}
        {s.reasonText && (
          <>
            {' '}
            · <bdi>{s.reasonText}</bdi>
          </>
        )}
      </p>
      {!s.isCatalogAlternative && <p>{t('substitution.notListed')}</p>}
    </div>
  );
}
