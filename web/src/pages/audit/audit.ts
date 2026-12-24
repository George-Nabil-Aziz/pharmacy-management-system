import { useTranslation } from 'react-i18next';

export interface AuditEntry {
  id: string;
  eventCode: string;
  outcome: 'Succeeded' | 'Failed';
  branchId: string | null;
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
}

/** Translated names of events, records and fields. What has no translation yet is shown as the server calls it. */
export function useAuditNames() {
  const { t, i18n } = useTranslation(['audit', 'auditEvents', 'settings']);
  const translated = (key: string, fallback: string) => (i18n.exists(key) ? t(key) : fallback);
  return {
    // Event codes contain dots: SETTINGS.BRANCH_SETTING_CHANGED.
    event: (code: string) => t(code, { ns: 'auditEvents', keySeparator: false }),
    entity: (type: string) => translated(`audit:entities.${type}`, type),
    field: (name: string) => translated(`settings:names.${name}`, translated(`audit:fields.${name}`, name)),
  };
}
