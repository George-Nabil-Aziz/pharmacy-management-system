import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Acknowledgement, Cart } from '../../stores/cart';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { OverrideDialog } from '../../ui/OverrideDialog';
import { ALLERGY_REASONS, prescribedBy, type AllergyMatch, type useAllergyCheck } from './allergyCheck';

interface Props {
  branchId: string;
  cart: Cart;
  allergies: ReturnType<typeof useAllergyCheck>;
  onAcknowledged: (acknowledgements: Acknowledgement[]) => void;
  onApproved: (approval: NonNullable<Cart['allergyApproval']>) => void;
}

/** What the allergies of the patient mean for the cart (US-07-07). It helps to decide; the pharmacist decides. */
export function AllergyPanel({ branchId, cart, allergies, onAcknowledged, onApproved }: Props) {
  const { t } = useTranslation(['pos', 'patients']);
  const format = useFormatSettings();
  const medicineName = useNameInCart(cart);
  const [dialog, setDialog] = useState<'acknowledge' | 'approve' | null>(null);
  const { check, own, open, approved } = allergies;
  if (!allergies.needed) return null;
  if (allergies.error) {
    return (
      <Alert tone="danger">
        <p className="font-semibold">{t('allergy.unavailable')}</p>
        <ErrorAlert error={allergies.error} />
        <Button variant="secondary" className="mt-3 text-ink" busy={allergies.loading} onClick={() => void allergies.refetch()}>
          {t('common:retry')}
        </Button>
      </Alert>
    );
  }
  if (!check) return <p role="status">{t('allergy.checking')}</p>;
  const unknown = cart.lines.filter((l, i) => check.medicinesWithoutIngredients.includes(l.medicine.id) && cart.lines.findIndex((o) => o.medicine.id === l.medicine.id) === i);
  const notChecked = (
    <p>
      {t('allergy.noIngredients')} <bdi>{unknown.map((l) => medicineName(l.medicine.id)).join(format.language === 'ar' ? '، ' : ', ')}</bdi>
    </p>
  );
  return (
    <div className="space-y-3">
      {check.matches.length > 0 && (
        <Alert tone="danger">
          <h2 className="font-semibold">{t('allergy.title')}</h2>
          <ul className="mt-2 space-y-1">
            {check.matches.map((m) => (
              <li key={`${m.medicineId}${m.allergyId}`}>
                <MatchText match={m} medicine={medicineName(m.medicineId)} />
                {prescribedBy(check, m) && <p className="text-sm">{t('allergy.onPrescription', { name: prescribedBy(check, m) })}</p>}
              </li>
            ))}
          </ul>
          {check.mode === 'Block' ? (
            <p className="mt-2 font-semibold">{t('allergy.blocked')}</p>
          ) : own.length > 0 && (
            <div className="mt-3 flex flex-wrap items-center gap-3">
              {open.length === 0 && <p>{approved ? (check.requiredOverride ? t('allergy.approvedBy', { name: cart.allergyApproval!.by }) : t('allergy.acknowledged')) : t('allergy.needsApproval')}</p>}
              <Button variant="secondary" className="text-ink" onClick={() => setDialog('acknowledge')}>
                {t(open.length > 0 ? 'allergy.acknowledge' : 'allergy.change')}
              </Button>
              {open.length === 0 && !approved && (
                <Button variant="secondary" className="text-ink" onClick={() => setDialog('approve')}>
                  {t('allergy.askApproval')}
                </Button>
              )}
            </div>
          )}
          <p className="mt-2 text-sm">{t('allergy.disclaimer')}</p>
        </Alert>
      )}
      {check.unmatchedFreeTextAllergyCount > 0 && <Alert tone="warning">{t('allergy.freeText', { count: check.unmatchedFreeTextAllergyCount, number: formatNumber(check.unmatchedFreeTextAllergyCount, format) })}</Alert>}
      {unknown.length > 0 &&
        (check.allergyStatus === 'HasAllergies' ? (
          <Alert tone="warning">
            <p className="font-semibold">{t('allergy.hasAllergies')}</p>
            {notChecked}
          </Alert>
        ) : (
          <div className="text-sm text-muted">{notChecked}</div>
        ))}
      {dialog === 'acknowledge' && <AcknowledgeDialog cart={cart} matches={own} mayAcknowledge={check.canAcknowledge} onClose={() => setDialog(null)} onSave={onAcknowledged} />}
      {dialog === 'approve' && check.requiredOverride && (
        <OverrideDialog
          branchId={branchId}
          title={t('allergy.askApproval')}
          required={check.requiredOverride}
          onClose={() => setDialog(null)}
          onApproved={(granted) => {
            onApproved({ ...granted, contextHash: check.requiredOverride!.contextHash });
            setDialog(null);
          }}
        >
          <ul className="list-disc space-y-1 ps-6">
            {own.map((m) => (
              <li key={`${m.medicineId}${m.allergyId}`}>
                <MatchText match={m} medicine={medicineName(m.medicineId)} />
                {': '}
                {t(`allergy.reasons.${cart.acknowledgements.find((a) => a.medicineId === m.medicineId && a.allergyId === m.allergyId)?.reasonCode ?? 'Other'}`)}
              </li>
            ))}
          </ul>
        </OverrideDialog>
      )}
    </div>
  );
}

function useNameInCart(cart: Cart) {
  const nameOf = useMedicineNames();
  return (id: string) => {
    const line = cart.lines.find((l) => l.medicine.id === id);
    return line ? nameOf(line.medicine).primary : '';
  };
}

function MatchText({ match: m, medicine }: { match: AllergyMatch; medicine: string }) {
  const { t } = useTranslation(['pos', 'patients']);
  const { language } = useFormatSettings();
  return (
    <>
      <bdi className="font-semibold">{medicine}</bdi> — <bdi>{localName({ nameEn: m.ingredientNameEn, nameAr: m.ingredientNameAr }, language)}</bdi>
      {m.severity && <> · {t(`patients:allergies.severities.${m.severity}`)}</>}
      {m.reaction && (
        <>
          {' '}
          · <bdi>{m.reaction}</bdi>
        </>
      )}
      {m.detailRestricted && <> · {t('allergy.restricted')}</>}
    </>
  );
}

type Answer = { reasonCode: string; reasonText: string };

function AcknowledgeDialog({ cart, matches, mayAcknowledge, onSave, onClose }: { cart: Cart; matches: AllergyMatch[]; mayAcknowledge: boolean; onSave: Props['onAcknowledged']; onClose: () => void }) {
  const { t } = useTranslation(['pos', 'patients']);
  const medicineName = useNameInCart(cart);
  const [answers, setAnswers] = useState<Answer[]>(() =>
    matches.map((m) => {
      const given = cart.acknowledgements.find((a) => a.medicineId === m.medicineId && a.allergyId === m.allergyId);
      return { reasonCode: given?.reasonCode ?? '', reasonText: given?.reasonText ?? '' };
    }),
  );
  const [checked, setChecked] = useState(false);
  const edit = (index: number, values: Partial<Answer>) => setAnswers(answers.map((a, i) => (i === index ? { ...a, ...values } : a)));
  const textError = ({ reasonCode, reasonText }: Answer) => {
    const text = reasonText.trim();
    return (reasonCode === 'Other' && text === '') || (text !== '' && text.length < 5) ? 'PATIENTS.ALLERGY_ACK_REASON_REQUIRED' : undefined;
  };
  return (
    <FormDialog
      title={t('allergy.acknowledge')}
      submitLabel={t('allergy.confirm')}
      busy={false}
      failure={null}
      onClose={onClose}
      onSubmit={(e) => {
        e.preventDefault();
        setChecked(true);
        if (answers.some((a) => a.reasonCode === '' || textError(a))) return;
        onSave(matches.map((m, i) => ({ medicineId: m.medicineId, allergyId: m.allergyId, reasonCode: answers[i].reasonCode, reasonText: answers[i].reasonText.trim() || null })));
        onClose();
      }}
    >
      {matches.map((m, i) => (
        <fieldset key={`${m.medicineId}${m.allergyId}`} className="space-y-3 rounded-md border border-line p-3">
          <legend className="px-1">
            <MatchText match={m} medicine={medicineName(m.medicineId)} />
          </legend>
          <SelectField label={t('allergy.reason')} error={checked && answers[i].reasonCode === '' ? 'COMMON.REQUIRED' : undefined} value={answers[i].reasonCode} onChange={(e) => edit(i, { reasonCode: e.target.value })}>
            <option value="">{t('allergy.choose')}</option>
            {ALLERGY_REASONS.map((r) => (
              <option key={r} value={r}>
                {t(`allergy.reasons.${r}`)}
              </option>
            ))}
          </SelectField>
          <TextField label={t(answers[i].reasonCode === 'Other' ? 'allergy.text' : 'allergy.textOptional')} dir="auto" autoComplete="off" maxLength={500} error={checked ? textError(answers[i]) : undefined} value={answers[i].reasonText} onChange={(e) => edit(i, { reasonText: e.target.value })} />
        </fieldset>
      ))}
      {!mayAcknowledge && <p>{t('allergy.pharmacistNext')}</p>}
      <p className="text-sm text-muted">{t('allergy.disclaimer')}</p>
    </FormDialog>
  );
}
