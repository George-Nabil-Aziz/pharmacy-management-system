import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { formatDate, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useLive } from '../../stores/live';

export interface Notification {
  id: string;
  type: string;
  branchId: string | null;
  severity: 'Information' | 'Warning' | 'Critical';
  /** Keys of the notifications file, for example `notifications:lowStock.title`. */
  titleKey: string;
  bodyKey: string;
  parameters: Record<string, unknown>;
  entity: { type: string; id: string } | null;
  status: 'Unread' | 'Read' | 'Dismissed';
  createdAt: string;
  /** Its position in the list. */
  cursor?: string;
}

export interface UnreadCount {
  total: number;
  byBranch: Record<string, number>;
}

export const NOTIFICATIONS = ['org', 'notifications'];

/** Same list as NotificationRoutes on the server, with the name of each type in the notifications file. */
export const NOTIFICATION_TYPES: Record<string, string> = {
  LOW_STOCK: 'lowStock',
  NEAR_EXPIRY: 'nearExpiry',
  EXPIRED_DETECTED: 'expiredDetected',
  CASH_VARIANCE_ABOVE_THRESHOLD: 'cashVarianceAboveThreshold',
  CASH_SESSION_FORCE_CLOSED: 'cashSessionForceClosed',
  CASH_SESSION_STILL_OPEN: 'cashSessionStillOpen',
  ATTACHMENT_INFECTED: 'attachmentInfected',
  RETURN_PENDING_APPROVAL: 'returnPendingApproval',
  RETURN_REJECTED: 'returnRejected',
  RECONCILIATION_DRIFT_DETECTED: 'reconciliationDriftDetected',
  PO_PENDING_APPROVAL: 'orderPendingApproval',
  PO_APPROVED: 'orderApproved',
  PO_REJECTED: 'orderRejected',
  PO_CANCELLED: 'orderCancelled',
  PO_CLOSED: 'orderClosed',
  PO_RECEIVED: 'orderReceived',
  ADJUSTMENT_PENDING_APPROVAL: 'adjustmentPendingApproval',
  EXPENSE_PENDING_APPROVAL: 'expensePendingApproval',
  EXPENSE_APPROVED: 'expenseApproved',
  EXPENSE_REJECTED: 'expenseRejected',
  PAYABLES_DRIFT_DETECTED: 'payablesDriftDetected',
  FIGURES_DRIFT_DETECTED: 'figuresDriftDetected',
  SUSPICIOUS_ACTIVITY_DETECTED: 'suspiciousActivityDetected',
  AUDIT_CHAIN_INTEGRITY_FAILURE: 'auditChainFailure',
  BACKGROUND_JOB_FAILING: 'backgroundJobFailing',
  EXPORT_READY: 'exportReady',
  EXPORT_FAILED: 'exportFailed',
  DIGEST: 'digest',
};

/** The server tells it; without a line to the server the page asks every minute, and always when the window gets the focus again (US-10-12). */
export function useUnreadCount() {
  const connected = useLive((s) => s.connected);
  return useQuery({
    queryKey: [...NOTIFICATIONS, 'unread'],
    queryFn: () => apiFetch<UnreadCount>('/notifications/unread-count'),
    refetchInterval: connected ? 300_000 : 60_000, // also with a line, because a message can be lost
    refetchOnWindowFocus: 'always',
  });
}

/** Marks as read, dismisses, or marks everything as read, then reads the lists and the count again. */
export function useNotificationActions() {
  const queries = useQueryClient();
  return useMutation({
    mutationFn: (path: `${string}/read` | `${string}/dismiss` | 'read-all') => apiFetch(`/notifications/${path}`, { method: 'POST' }),
    onSettled: () => queries.invalidateQueries({ queryKey: NOTIFICATIONS }),
  });
}

const MONEY = ['valuation', 'variance', 'amount'];
const DATES = ['businessDate'];

/** The title and the text of a notification in the user's language and formats. */
export function useNotificationText() {
  const { t } = useTranslation(['notifications', 'exports', 'operations']);
  const format = useFormatSettings();
  const nameOf = useMedicineNames();
  const nameOfMedicine = ({ en, ar }: { en: string; ar: string | null }) => nameOf({ tradeNameEn: en, tradeNameAr: ar }).primary;
  const show = (name: string, value: unknown) => {
    if (value === null || value === undefined) return '';
    if (DATES.includes(name)) return formatDate(String(value), format);
    if (MONEY.includes(name)) return formatMoney(Number(value), format);
    if (name === 'exportKind') return t(`exports:kinds.${String(value)}`);
    if (name === 'jobName') return t(`operations:names.${String(value)}`);
    if (name === 'types') return (value as { type: string; count: number }[]).map((x) => t('digest.item', { title: t(`${NOTIFICATION_TYPES[x.type]}.title`), number: formatNumber(x.count, format) })).join(t('rules.separator'));
    if (name === 'documentKind') return t(`documentKinds.${String(value)}`);
    if (typeof value === 'number') return formatNumber(value, format);
    const text = name === 'medicineName' ? nameOfMedicine(value as { en: string; ar: string | null }) : String(value);
    return `\u2068${text}\u2069`; // keeps an English medicine name in one piece inside Arabic text
  };
  return (n: Notification) => {
    const values = Object.fromEntries(Object.entries(n.parameters).map(([name, value]) => [name, show(name, value)]));
    return { title: t(n.titleKey, values), body: t(n.bodyKey, values) };
  };
}
