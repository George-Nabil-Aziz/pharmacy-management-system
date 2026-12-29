export const STATUSES = ['Draft', 'PendingVerification', 'Verified', 'PartiallyDispensed', 'FullyDispensed', 'Cancelled', 'Expired'] as const;
export type Status = (typeof STATUSES)[number];

export const ROUTES = ['Oral', 'Topical', 'Injection', 'Inhalation', 'Ophthalmic', 'Otic', 'Nasal', 'Rectal', 'Vaginal', 'Other'] as const;
export const UNITS = ['Pack', 'BaseUnit'] as const;
export const SCAN_STATUSES = ['Pending', 'Clean', 'Infected', 'ScanFailed', 'NotScanned'] as const;

/** What a list may show: nothing about the medicines. */
export interface PrescriptionListItem {
  id: string;
  branchId: string;
  number: string;
  prescriptionDate: string;
  status: Status;
  patientId: string | null;
  patientName: string | null;
  prescriberName: string;
  itemCount: number;
  /** Items that are not completely dispensed. */
  remainingItemCount: number;
}

export const SUBSTITUTION_REASONS = ['GenericSubstitution', 'OutOfStock', 'PatientRequest', 'Other'] as const;

/** Another medicine that a pharmacist approved for the rest of an item (US-08-16). Quantities in units. */
export interface Substitution {
  id: string;
  substituteMedicineId: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  strengthText: string | null;
  prescriptionClass: 'OTC' | 'PrescriptionOnly' | 'Controlled';
  /** The rest of the item that it replaces. */
  itemQuantityBaseUnits: number;
  substituteQuantityBaseUnits: number;
  dispensedQuantityBaseUnits: number;
  reason: (typeof SUBSTITUTION_REASONS)[number];
  reasonText: string | null;
  isCatalogAlternative: boolean;
  approvedByName: string;
  approvedAt: string;
  isActive: boolean;
}

export interface PrescriptionItem {
  id: string;
  lineNo: number;
  medicineId: string | null;
  medicineNameEn: string | null;
  medicineNameAr: string | null;
  strengthText: string | null;
  prescriptionClass: 'OTC' | 'PrescriptionOnly' | 'Controlled' | null;
  /** The name as it was typed; kept after a catalog medicine was chosen for it. */
  freeTextMedicineName: string | null;
  /** False until a catalog medicine is chosen, which has to happen before verification. */
  isResolved: boolean;
  dosage: string | null;
  frequency: string | null;
  durationDays: number | null;
  route: (typeof ROUTES)[number] | null;
  instructions: string | null;
  prescribedQuantity: number;
  prescribedUnit: (typeof UNITS)[number];
  prescribedQuantityBaseUnits: number | null;
  dispensedQuantityBaseUnits: number;
  remainingQuantityBaseUnits: number | null;
  /** What a new substitution covers: without a unit that was begun with an earlier substitute. */
  availableQuantityBaseUnits: number | null;
  /** Oldest first; at most one is active. */
  substitutions: Substitution[];
}

export interface Attachment {
  attachmentId: string;
  contentType: 'image/jpeg' | 'image/png' | 'image/heic' | 'application/pdf';
  sizeBytes: number;
  scanStatus: (typeof SCAN_STATUSES)[number];
  uploadedAt: string;
  /** The same file is attached more than once. */
  isDuplicate: boolean;
}

/** What a sale took from one batch for an item; negative when the sale was voided. */
export interface DispensingRecord {
  id: string;
  prescriptionItemId: string;
  /** Null when the prescribed medicine itself was dispensed. */
  substitutionId: string | null;
  saleId: string;
  saleNumber: string;
  batchNumber: string;
  expiryDate: string;
  quantityBaseUnits: number;
  fillNumber: number;
  pharmacistName: string;
  dispensedAt: string;
  reversesDispensingRecordId: string | null;
  returnNumbers: string[];
}

export interface StatusChange {
  fromStatus: Status | null;
  toStatus: Status;
  /** Null when the system changed the status. */
  changedByName: string | null;
  changedAt: string;
  reason: string | null;
}

/** Every reading of a prescription with a patient is logged as access to medical data, so read it only to show it. */
export interface Prescription {
  id: string;
  branchId: string;
  number: string;
  status: Status;
  patientId: string | null;
  patientName: string | null;
  prescriberId: string;
  prescriberNameSnapshot: string;
  prescriberLicenseSnapshot: string | null;
  prescriptionDate: string;
  validityDays: number;
  /** The last valid day. */
  expiresOn: string;
  notes: string | null;
  refillsAllowed: number;
  /** Also the number of the present fill: 0 is the first dispensing. The quantities of the items are those of this fill. */
  refillsUsed: number;
  /** Null again after an edit: the prescription then has to be verified again. */
  verifiedAt: string | null;
  createdAt: string;
  items: PrescriptionItem[];
  removedItems: PrescriptionItem[];
  attachments: Attachment[];
  dispensingRecords: DispensingRecord[];
  /** Oldest first. */
  history: StatusChange[];
}

export const prescriptionsPath = (branchId: string) => `/branches/${branchId}/prescriptions`;
export const prescriptionsPage = (branchId: string) => `/b/${branchId}/prescriptions`;
export const prescriptionsKey = (branchId: string) => [['branch', branchId], 'prescriptions'];
export const prescriptionKey = (branchId: string, id: string) => [...prescriptionsKey(branchId), 'detail', id];

/** The rules of PrescriptionStatus and ScanStatus on the server. */
export const canEdit = (status: Status) => status === 'Draft' || status === 'PendingVerification' || status === 'Verified';
export const canCancel = (status: Status) => canEdit(status) || status === 'PartiallyDispensed';
export const canDispense = (status: Status) => status === 'Verified' || status === 'PartiallyDispensed';
export const canRefill = (p: Prescription) => p.status === 'FullyDispensed' && p.refillsUsed < p.refillsAllowed;
export const canAttach = (status: Status) => status !== 'Cancelled' && status !== 'Expired';
export const canRemoveAttachment = (status: Status) => status === 'Draft' || status === 'PendingVerification';
export const isViewable = (a: Attachment) => a.scanStatus === 'Clean' || a.scanStatus === 'NotScanned';

export const CANCEL_REASON = { min: 5, max: 500, code: 'PRESCRIPTIONS.CANCEL_REASON_REQUIRED' };
