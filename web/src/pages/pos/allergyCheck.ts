import { useQuery } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import type { Acknowledgement, Cart } from '../../stores/cart';
import type { RequiredOverride } from '../../ui/OverrideDialog';
import type { SEVERITIES } from '../patients/allergy';
import { posKey } from './pos';

export const ALLERGY_REASONS = ['PrescriberConfirmed', 'PatientConfirmedTolerance', 'AllergyRecordIncorrect', 'PurchaseForAnotherPerson', 'Other'] as const;

export interface AllergyMatch {
  medicineId: string;
  allergyId: string;
  ingredientNameEn: string;
  ingredientNameAr: string | null;
  /** Null, like the reaction, for users who may not read medical data. */
  severity: (typeof SEVERITIES)[number] | null;
  reaction: string | null;
  detailRestricted: boolean;
}

export interface AllergyCheck {
  /** Another one than asked for when that file was merged meanwhile: the patient who remains. */
  patientId: string;
  mode: 'Warn' | 'Block';
  allergyStatus: 'Unknown' | 'NoKnownAllergies' | 'HasAllergies';
  matches: AllergyMatch[];
  /** Allergies written as text, which nothing compares with the medicines. */
  unmatchedFreeTextAllergyCount: number;
  medicinesWithoutIngredients: string[];
  canAcknowledge: boolean;
  /** Set when every match is acknowledged by a user who may not do so. */
  requiredOverride: RequiredOverride | null;
  /** Already acknowledged by a pharmacist on the prescription in the cart (US-08-17); nobody is asked again. */
  acknowledgedOnPrescription: { medicineId: string; allergyId: string; by: string }[];
}

const isFor = (a: Pick<Acknowledgement, 'medicineId' | 'allergyId'>, m: AllergyMatch) => a.medicineId === m.medicineId && a.allergyId === m.allergyId;

/**
 * Compares the medicines of the cart with the allergies of its patient (US-07-07). Every request is written to the access log,
 * so it is asked again only when patient or medicines change. The sale is blocked until the answer is there and every alert is
 * settled; the server checks everything again when it records the sale.
 */
export function useAllergyCheck(branchId: string, cart: Cart, enabled: boolean) {
  const mayAcknowledge = useCan('patients.allergy-alerts.acknowledge');
  const medicineIds = [...new Set(cart.lines.map((l) => l.medicine.id))].sort();
  // Only the approval of somebody else depends on what was chosen.
  const acknowledgements = mayAcknowledge ? [] : cart.acknowledgements;
  const prescriptionItemIds = cart.lines.flatMap((l) => l.prescription?.itemId ?? []).sort();
  const needed = cart.patient !== null && medicineIds.length > 0;
  const query = useQuery({
    queryKey: [...posKey(branchId), 'allergies', cart.patient?.id, medicineIds, prescriptionItemIds, acknowledgements],
    queryFn: () => apiFetch<AllergyCheck>(`/branches/${branchId}/patients/${cart.patient!.id}/allergy-checks`, { method: 'POST', body: { medicineIds, prescriptionItemIds, acknowledgements } }),
    enabled: enabled && needed,
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });
  const check = needed ? query.data : undefined;
  /** The matches that are settled here, not on the prescription. */
  const own = check?.matches.filter((m) => !prescribedBy(check, m)) ?? [];
  const open = own.filter((m) => !cart.acknowledgements.some((a) => isFor(a, m)));
  const approval = useValid(cart.allergyApproval);
  const approved = !check?.requiredOverride || approval?.contextHash === check.requiredOverride.contextHash;
  return {
    needed,
    check,
    error: needed ? query.error : null,
    loading: needed && query.isFetching,
    refetch: query.refetch,
    own,
    open,
    approved,
    /** Nothing about allergies stops the sale. */
    settled: !needed || (check !== undefined && !query.isFetching && (check.matches.length === 0 || (check.mode === 'Warn' && open.length === 0 && approved))),
  };
}

/** Null once the approval has expired. */
function useValid<T extends { expiresAt: string }>(approval: T | null): T | null {
  const [now, setNow] = useState(() => Date.now());
  const until = approval ? Date.parse(approval.expiresAt) : 0;
  useEffect(() => {
    if (!until) return;
    const timer = setTimeout(() => setNow(Date.now()), Math.max(0, until - Date.now()) + 50);
    return () => clearTimeout(timer);
  }, [until]);
  return approval && until > now ? approval : null;
}

/** Who acknowledged a match on the prescription. */
export const prescribedBy = (check: AllergyCheck, m: AllergyMatch) => check.acknowledgedOnPrescription.find((a) => isFor(a, m))?.by;

/** What the sale sends about its patient: only the acknowledgements that a match still asks for. */
export const patientBody = (cart: Cart, check: AllergyCheck | undefined) => ({
  patientId: cart.patient?.id ?? null,
  allergyAcknowledgements: cart.acknowledgements.filter((a) => check?.matches.some((m) => isFor(a, m))),
  allergyOverrideId: check?.requiredOverride ? (cart.allergyApproval?.overrideId ?? null) : null,
});
