import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { asText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { FormDialog } from '../../ui/FormDialog';
import { HeaderFields } from './HeaderFields';
import { ItemFields } from './ItemFields';
import { emptyItem, headerSchema, itemBody, ITEM_SERVER_NAMES, itemsSchema, itemValues, refillsBody, SERVER_NAMES } from './prescriptionForm';
import type { Prescription, PrescriptionItem, Status } from './prescriptions';
import { useItemName } from './useItemName';

interface Props {
  /** `/branches/{id}/prescriptions/{id}` */
  path: string;
  record: Versioned<Prescription>;
  onReload: () => unknown;
  onClose: () => void;
}

/** Any change makes the verification of a pharmacist invalid, so it is said before the change (US-08-03-AC4). */
function VerifyAgainWarning({ status }: { status: Status }) {
  const { t } = useTranslation('prescriptions');
  return status === 'Verified' && <Alert tone="warning">{t('verifyAgain')}</Alert>;
}

/** Edits patient, prescriber, date and notes. */
export function HeaderDialog({ path, record, onSaved, onReload, onClose }: Props & { onSaved: (record: Versioned<Prescription>) => void }) {
  const { t } = useTranslation('prescriptions');
  const { timeZone } = useFormatSettings();
  const refills = useOrganizationSetting('AllowPrescriptionRefills', false);
  const [{ data: p, etag }] = useState(record); // what the user is editing, even when the page reads a newer version meanwhile
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    headerSchema(timeZone, p.validityDays),
    {
      patient: p.patientId ? { id: p.patientId, label: asText(p.patientName) } : null,
      prescriber: { id: p.prescriberId, label: p.prescriberNameSnapshot },
      prescriptionDate: p.prescriptionDate,
      notes: asText(p.notes),
      refillsAllowed: asText(p.refillsAllowed),
    },
    async ({ patient, prescriber, prescriptionDate, notes, refillsAllowed }) => {
      const body = { patientId: patient?.id ?? null, prescriberId: prescriber?.id, prescriptionDate, notes, ...refillsBody(refills, refillsAllowed) };
      onSaved(await apiFetchWithEtag<Prescription>(path, { method: 'PATCH', body, ifMatch: etag ?? undefined }));
    },
    SERVER_NAMES,
  );
  return (
    <FormDialog title={t('edit')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload} wide>
      <VerifyAgainWarning status={p.status} />
      <HeaderFields control={form.control} field={field} errorOf={errorOf} validityDays={p.validityDays} />
    </FormDialog>
  );
}

/** Adds an item, or edits `item` (US-08-04). */
export function ItemDialog({ path, record, item, onSaved, onReload, onClose }: Props & { item?: PrescriptionItem; onSaved: () => Promise<unknown> }) {
  const { t } = useTranslation('prescriptions');
  const name = useItemName();
  const [{ data: p, etag }] = useState(record);
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    itemsSchema,
    { items: [item ? itemValues(item, name(item)) : emptyItem] },
    async ({ items: [values] }) => {
      await apiFetch(item ? `${path}/items/${item.id}` : `${path}/items`, { method: item ? 'PATCH' : 'POST', body: itemBody(values), ifMatch: etag ?? undefined });
      await onSaved();
    },
    ITEM_SERVER_NAMES,
  );
  return (
    <FormDialog title={t(item ? 'item.edit' : 'item.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload} wide>
      <VerifyAgainWarning status={p.status} />
      <ItemFields control={form.control} field={field} errorOf={errorOf} index={0} />
    </FormDialog>
  );
}

export function RemoveItemDialog({ path, record: { data, etag }, item, onSaved, onReload, onClose }: Props & { item: PrescriptionItem; onSaved: () => Promise<unknown> }) {
  const { t } = useTranslation('prescriptions');
  const name = useItemName()(item);
  const remove = async () => {
    await apiFetch(`${path}/items/${item.id}`, { method: 'DELETE', ifMatch: etag ?? undefined });
    await onSaved();
  };
  return (
    <ConfirmDialog title={t('item.removeOf', { name })} confirmLabel={t('item.remove')} danger onConfirm={remove} onClose={onClose} onReload={onReload}>
      <VerifyAgainWarning status={data.status} />
      <p>{t('item.removeHelp')}</p>
    </ConfirmDialog>
  );
}
