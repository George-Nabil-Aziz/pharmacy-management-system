import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatNumber, toWesternDigits } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Cart, PosMedicine, PrescribedLine, Unit } from '../../stores/cart';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable, type Page } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { CheckboxField, TextField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { QueryView } from '../../ui/QueryView';
import type { Patient } from '../patients/patients';
import type { PrescriptionAlert, PrescriptionAlerts } from '../prescriptions/alerts';
import { AlertText } from '../prescriptions/AlertText';
import { prescriptionsKey, prescriptionsPath, type PrescriptionListItem } from '../prescriptions/prescriptions';
import { useStockText } from './pos';

type Suggestion = { unit: Unit; quantity: number; needsRounding: boolean };

/** What remains of a prescription, with what is needed to sell it (US-08-12-AC1). */
export interface DispensingContext {
  prescriptionId: string;
  number: string;
  patientId: string | null;
  patientName: string | null;
  prescriberName: string;
  expiresOn: string;
  /** Allergies that concern the items. The cart settles the open ones. */
  alerts: PrescriptionAlert[];
  allergyCheck: PrescriptionAlerts['status'];
  items: {
    itemId: string;
    dosage: string | null;
    frequency: string | null;
    instructions: string | null;
    remainingQuantityBaseUnits: number;
    /** What can be given of the prescribed medicine; it can be less than what remains once a substitute was given in part. */
    availableQuantityBaseUnits: number;
    /** Null when the medicine is no longer sold. */
    medicine: PosMedicine | null;
    suggested: Suggestion | null;
    /** The other medicine that a pharmacist approved for the rest (US-08-16); at most one. */
    approvedSubstitutes: { substitutionId: string; medicineId: string; availableQuantityBaseUnits: number; medicine: PosMedicine | null; suggested: Suggestion | null }[];
  }[];
}

type Item = DispensingContext['items'][number];

interface Props {
  branchId: string;
  cart: Cart;
  /** Opened for this prescription. */
  initial: string | null;
  onAdd: (patient: Cart['patient'], items: PrescribedLine[]) => void;
  onClose: () => void;
}

/** Finds a verified prescription and puts what remains of it in the cart (US-06-26, US-06-27). */
export function PrescriptionDialog({ branchId, cart, initial, onAdd, onClose }: Props) {
  const { t } = useTranslation('pos');
  const [chosen, setChosen] = useState(initial);
  return (
    <Dialog title={t('prescription.title')} onClose={onClose} wide>
      {chosen ? <Context branchId={branchId} id={chosen} cart={cart} onAdd={onAdd} onBack={() => setChosen(null)} /> : <Find branchId={branchId} cart={cart} onChoose={setChosen} onClose={onClose} />}
    </Dialog>
  );
}

function Find({ branchId, cart, onChoose, onClose }: { branchId: string; cart: Cart; onChoose: (id: string) => void; onClose: () => void }) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const [mayList, mayReadMedical] = [useCan('prescriptions.prescriptions.read'), useCan('patients.medical.read')];
  const [typed, setTyped] = useState('');
  const [number, setNumber] = useState('');
  const filter = number ? { number } : cart.patient && mayReadMedical ? { patientId: cart.patient.id } : null;
  const found = useQuery({
    queryKey: [...prescriptionsKey(branchId), 'dispensable', filter],
    queryFn: () => apiFetch<Page<PrescriptionListItem>>(withQuery(prescriptionsPath(branchId), { ...filter, hasRemaining: 'true', pageSize: 50 })),
    enabled: mayList && filter !== null,
    staleTime: 0,
  });
  return (
    <>
      <form
        noValidate
        className="mb-4 flex flex-wrap items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          setNumber(toWesternDigits(typed).trim().toUpperCase());
        }}
      >
        <div className="min-w-56 grow">
          <TextField label={t('prescription.number')} dir="ltr" autoComplete="off" maxLength={40} data-autofocus value={typed} onChange={(e) => setTyped(e.target.value)} />
        </div>
        <Button type="submit" variant="secondary">
          {t('prescription.find')}
        </Button>
      </form>
      {filter === null ? (
        <p>{t('prescription.findHelp')}</p>
      ) : (
        <QueryView query={found}>
          {(page) => (
            <DataTable
              caption={t('prescription.title')}
              rows={page.items.filter((p) => p.status === 'Verified' || p.status === 'PartiallyDispensed')}
              empty={t('prescription.none')}
              columns={[
                {
                  header: t('prescription.number'),
                  cell: (p) => (
                    <Button variant="quiet" onClick={() => onChoose(p.id)}>
                      <bdi dir="ltr">{p.number}</bdi>
                    </Button>
                  ),
                },
                { header: t('prescription.date'), cell: (p) => <bdi>{formatDate(p.prescriptionDate, format)}</bdi> },
                { header: t('patient.title'), cell: (p) => <bdi>{p.patientName ?? '—'}</bdi> },
                { header: t('prescription.prescriber'), cell: (p) => <bdi>{p.prescriberName}</bdi> },
              ]}
            />
          )}
        </QueryView>
      )}
      <DialogActions>
        <Button variant="secondary" onClick={onClose}>
          {t('common:cancel')}
        </Button>
      </DialogActions>
    </>
  );
}

function Context({ branchId, id, cart, onAdd, onBack }: { branchId: string; id: string; cart: Cart; onAdd: Props['onAdd']; onBack: () => void }) {
  const { t } = useTranslation(['pos', 'prescriptions']);
  const medicineName = useMedicineNames();
  /** Items that are given as prescribed although a substitute was approved. */
  const [prescribed, setPrescribed] = useState<string[]>([]);
  const nameIn = (p: DispensingContext, a: PrescriptionAlert) => {
    const medicine = p.items.flatMap((i) => [i.medicine, ...i.approvedSubstitutes.map((s) => s.medicine)]).find((m) => m?.id === a.medicineId);
    return medicine ? medicineName(medicine).primary : '';
  };
  const format = useFormatSettings();
  const stockText = useStockText();
  const context = useQuery({ queryKey: [...prescriptionsKey(branchId), 'dispensing', id], queryFn: () => apiFetch<DispensingContext>(`${prescriptionsPath(branchId)}/${id}/dispensing-context`), staleTime: 0, gcTime: 0, retry: false });
  // The file in the cart may have been merged after it was chosen (US-07-15); the prescription already names the one that remains.
  const mayFind = useCan('patients.profiles.read');
  const differs = Boolean(context.data?.patientId && cart.patient && cart.patient.id !== context.data.patientId);
  const inCart = useQuery({ queryKey: [...prescriptionsKey(branchId), 'patient-in-cart', cart.patient?.id], queryFn: () => apiFetch<Patient>(`/patients/${cart.patient!.id}`), enabled: mayFind && differs, staleTime: 0, gcTime: 0, retry: false });
  return (
    <>
      <QueryView query={context}>
        {(p) => {
          /** The approved substitute, unless the user wants the prescribed medicine or there is no substitute to give. */
          const given = (i: Item) => {
            const [substitute] = i.approvedSubstitutes;
            return substitute?.suggested && !(prescribed.includes(i.itemId) && i.suggested) ? substitute : i;
          };
          const lines = p.items.flatMap((i) => {
            const { medicine, suggested, availableQuantityBaseUnits: remaining } = given(i);
            return medicine && suggested ? [{ medicine, unit: suggested.unit, quantity: suggested.quantity, prescription: { itemId: i.itemId, number: p.number, patientId: p.patientId, remaining, rounding: false } }] : [];
          });
          const otherPatient = differs && inCart.data?.mergedInto?.id !== p.patientId;
          return (
            <div className="space-y-4">
              <p>
                <bdi dir="ltr" className="font-semibold">
                  {p.number}
                </bdi>{' '}
                · <bdi>{p.patientName ?? t('prescription.noPatient')}</bdi> · <bdi>{p.prescriberName}</bdi> · {t('prescription.validUntil')} <bdi>{formatDate(p.expiresOn, format)}</bdi>
              </p>
              {otherPatient && !inCart.isFetching && <Alert tone="danger">{t('prescription.otherPatient')}</Alert>}
              {p.allergyCheck === 'NoPatient' && <p className="text-sm text-muted">{t('prescriptions:alerts.noPatient')}</p>}
              {p.allergyCheck === 'Unavailable' && <Alert tone="warning">{t('prescriptions:alerts.unavailable')}</Alert>}
              {p.alerts.length > 0 && (
                <Alert tone="danger">
                  <p className="font-semibold">{t('prescriptions:alerts.title')}</p>
                  <ul className="mt-2 space-y-2">
                    {p.alerts.map((a) => (
                      <li key={`${a.itemId}${a.alertKey}`}>
                        <AlertText alert={a} medicine={nameIn(p, a)} />
                      </li>
                    ))}
                  </ul>
                  <p className="mt-2 text-sm">{t('prescriptions:alerts.disclaimer')}</p>
                </Alert>
              )}
              <DataTable
                caption={t('prescription.items')}
                rows={p.items.map((i) => ({ ...i, id: i.itemId }))}
                empty={t('prescription.none')}
                columns={[
                  {
                    header: t('medicine'),
                    cell: (i) => (
                      <>
                        {i.medicine ? <MedicineName medicine={i.medicine} /> : t('prescription.notSold')}
                        {i.approvedSubstitutes.map((s) => (
                          <div key={s.substitutionId} className="my-1 border-s-2 border-accent ps-2">
                            <p className="text-sm text-muted">{t('prescription.substitute')}</p>
                            {s.medicine ? <MedicineName medicine={s.medicine} /> : t('prescription.notSold')}
                            {s.medicine && <p className="text-sm">{t('prescription.substituteStock', { units: formatNumber(s.availableQuantityBaseUnits, format), stock: stockText(s.medicine) })}</p>}
                          </div>
                        ))}
                        {i.approvedSubstitutes.some((s) => s.suggested) && i.suggested && (
                          <CheckboxField
                            label={t('prescription.givePrescribed')}
                            checked={prescribed.includes(i.itemId)}
                            onChange={(e) => setPrescribed(e.target.checked ? [...prescribed, i.itemId] : prescribed.filter((id) => id !== i.itemId))}
                          />
                        )}
                        <p className="text-sm text-muted">
                          <bdi>{[i.dosage, i.frequency, i.instructions].filter(Boolean).join(' · ')}</bdi>
                        </p>
                      </>
                    ),
                  },
                  { header: t('prescription.remaining'), numeric: true, cell: (i) => formatNumber(i.remainingQuantityBaseUnits, format) },
                  { header: t('prescription.stock'), cell: (i) => i.medicine && stockText(i.medicine) },
                ]}
              />
              <Button className="w-full" disabled={lines.length === 0 || otherPatient} onClick={() => onAdd(p.patientId ? { id: p.patientId, name: p.patientName ?? '' } : null, lines)}>
                {t('prescription.add')}
              </Button>
            </div>
          );
        }}
      </QueryView>
      <DialogActions>
        <Button variant="secondary" onClick={onBack}>
          {t('prescription.another')}
        </Button>
      </DialogActions>
    </>
  );
}
