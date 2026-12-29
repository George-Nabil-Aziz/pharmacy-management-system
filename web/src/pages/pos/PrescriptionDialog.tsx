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
import { TextField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { QueryView } from '../../ui/QueryView';
import type { PrescriptionAlert, PrescriptionAlerts } from '../prescriptions/alerts';
import { AlertText } from '../prescriptions/AlertText';
import { prescriptionsKey, prescriptionsPath, type PrescriptionListItem } from '../prescriptions/prescriptions';
import { useStockText } from './pos';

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
    /** Null when the medicine is no longer sold. */
    medicine: PosMedicine | null;
    suggested: { unit: Unit; quantity: number; needsRounding: boolean } | null;
  }[];
}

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
  const nameIn = (p: DispensingContext, a: PrescriptionAlert) => {
    const medicine = p.items.find((i) => i.itemId === a.itemId)?.medicine;
    return medicine ? medicineName(medicine).primary : '';
  };
  const format = useFormatSettings();
  const stockText = useStockText();
  const context = useQuery({ queryKey: [...prescriptionsKey(branchId), 'dispensing', id], queryFn: () => apiFetch<DispensingContext>(`${prescriptionsPath(branchId)}/${id}/dispensing-context`), staleTime: 0, gcTime: 0, retry: false });
  return (
    <>
      <QueryView query={context}>
        {(p) => {
          const lines = p.items.flatMap((i) =>
            i.medicine && i.suggested
              ? [{ medicine: i.medicine, unit: i.suggested.unit, quantity: i.suggested.quantity, prescription: { itemId: i.itemId, number: p.number, patientId: p.patientId, remaining: i.remainingQuantityBaseUnits, rounding: false } }]
              : [],
          );
          const otherPatient = p.patientId !== null && cart.patient !== null && cart.patient.id !== p.patientId;
          return (
            <div className="space-y-4">
              <p>
                <bdi dir="ltr" className="font-semibold">
                  {p.number}
                </bdi>{' '}
                · <bdi>{p.patientName ?? t('prescription.noPatient')}</bdi> · <bdi>{p.prescriberName}</bdi> · {t('prescription.validUntil')} <bdi>{formatDate(p.expiresOn, format)}</bdi>
              </p>
              {otherPatient && <Alert tone="danger">{t('prescription.otherPatient')}</Alert>}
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
