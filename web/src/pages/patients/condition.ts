export const CONDITION_STATUSES = ['Active', 'Resolved', 'EnteredInError'] as const;

export interface Condition {
  id: string;
  /** Empty when the patient was anonymized. */
  name: string;
  code: string | null;
  codeSystem: string | null;
  onsetYear: number | null;
  status: (typeof CONDITION_STATUSES)[number];
  statusReason: string | null;
  recordedByName: string;
  recordedAt: string;
  eTag: string;
}
