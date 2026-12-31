import { useTranslation } from 'react-i18next';

/** What the nightly evaluation looks for, as the server has it (SuspiciousRule). */
export const SUSPICIOUS_RULES = ['ExcessiveVoids', 'ExcessiveDiscountRequests', 'ExcessiveDiscountApprovals', 'AfterHoursLogin', 'FailedLoginBurst'] as const;

export interface AuditEntry {
  id: string;
  eventCode: string;
  outcome: 'Succeeded' | 'Failed';
  branchId: string | null;
  /** `System`: a background job, without a user. */
  actorType: 'User' | 'System';
  actorName: string | null;
  /** False when the user was deactivated since. */
  actorActive: boolean;
  entityType: string;
  entityId: string;
  correlationId: string;
  occurredAt: string;
}

export interface AuditDetail {
  entry: AuditEntry;
  changes: Record<string, { before: unknown; after: unknown }>;
  ipAddress: string | null;
  userAgent: string | null;
  /** Unsealed for some seconds, then Sealed, and Verified after the next good check of the chain. */
  sealStatus: 'Unsealed' | 'Sealed' | 'Verified';
  chainSequence: number | null;
}

/** Translated names of events, records and fields. What has no translation yet is shown as the server calls it. */
export function useAuditNames() {
  const { t, i18n } = useTranslation(['audit', 'auditEvents', 'settings']);
  const translated = (key: string, fallback: string) => (i18n.exists(key) ? t(key) : fallback);
  return {
    // Event codes contain dots: SETTINGS.BRANCH_SETTING_CHANGED.
    event: (code: string) => t(code, { ns: 'auditEvents', keySeparator: false }),
    actor: (e: AuditEntry) => (e.actorType === 'System' ? t('system') : !e.actorName ? t('unknownActor') : e.actorActive ? e.actorName : t('inactiveActor', { name: e.actorName })),
    entity: (type: string) => translated(`audit:entities.${type}`, type),
    field: (name: string) => translated(`settings:names.${name}`, translated(`audit:fields.${name}`, name)),
  };
}
