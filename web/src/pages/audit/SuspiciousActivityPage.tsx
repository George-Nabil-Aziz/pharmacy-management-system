import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { dayIn, formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import type { SUSPICIOUS_RULES } from './audit';
import { AuditEntryDialog } from './AuditEntryDialog';

interface Finding {
  id: string;
  businessDate: string;
  rule: (typeof SUSPICIOUS_RULES)[number];
  branchId: string | null;
  userId: string;
  userName: string | null;
  count: number;
  threshold: number | null;
  /** In the order of `times`; empty for sign-ins. */
  auditLogIds: string[];
  times: string[];
}

/** What the evaluation of every night found: many voids or discounts, and unusual sign-ins (US-10-07). The last 7 days are shown until other dates are chosen. */
export function SuspiciousActivityPage() {
  const { t } = useTranslation('audit');
  const format = useFormatSettings();
  const branches = useSession((s) => s.me!.branches);
  const [seesUsers, seesEntries] = [useCan('identity.users.read'), useCan('audit.logs.read')];
  const navigate = useNavigate();
  const [shown, setShown] = useState<Finding | null>(null);
  const [entry, setEntry] = useState<string | null>(null);
  const { get, set } = useUrlFilters();
  const filters = { from: get('from') || dayIn(format.timeZone, -7), to: get('to') || dayIn(format.timeZone) };
  const report = useQuery({
    queryKey: ['org', 'suspicious', filters],
    queryFn: () => apiFetch<{ evaluatedUntil: string | null; items: Finding[] }>(withQuery('/audit/reports/suspicious-activity', filters)),
  });
  const number = (f: Finding) => {
    const count = formatNumber(f.count, format);
    return f.threshold === null ? count : t(f.rule === 'FailedLoginBurst' ? 'suspicious.fromLimit' : 'suspicious.aboveLimit', { count, limit: formatNumber(f.threshold, format) });
  };
  return (
    <>
      <PageHeader title={t('suspicious.title')} description={t('suspicious.help')} />
      <div role="search" className="mb-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <TextField label={t('from')} type="date" value={filters.from} max={filters.to} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" value={filters.to} min={filters.from} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <QueryView query={report}>
        {({ evaluatedUntil, items }) => (
          <>
            <p className="mb-4 text-muted">{evaluatedUntil ? t('suspicious.until', { date: formatDate(evaluatedUntil, format) }) : t('suspicious.never')}</p>
            <DataTable
              caption={t('suspicious.title')}
              rows={items}
              empty={t('suspicious.empty')}
              columns={[
                { header: t('suspicious.date'), cell: (f) => <bdi>{formatDate(f.businessDate, format)}</bdi> },
                { header: t('suspicious.what'), cell: (f) => t(`suspicious.rules.${f.rule}`) },
                {
                  header: t('actor'),
                  cell: (f) => {
                    const name = <bdi>{f.userName ?? t('unknownActor')}</bdi>;
                    return seesUsers ? (
                      <Link to={`/settings/users/${f.userId}`} className="text-accent underline">
                        {name}
                      </Link>
                    ) : (
                      name
                    );
                  },
                },
                ...(branches.length > 1 ? [{ header: t('branch'), cell: (f: Finding) => <bdi>{f.branchId ? branches.find((b) => b.id === f.branchId)?.name : t('wholeOrganization')}</bdi> }] : []),
                { header: t('suspicious.count'), cell: (f) => number(f) },
                {
                  header: t('suspicious.events'),
                  cell: (f) => (
                    <Button variant="quiet" aria-label={t('suspicious.showOf', { what: t(`suspicious.rules.${f.rule}`), name: f.userName ?? '' })} onClick={() => setShown(f)}>
                      {t('suspicious.show')}
                    </Button>
                  ),
                },
              ]}
            />
          </>
        )}
      </QueryView>
      {shown && !entry && (
        <Dialog title={t(`suspicious.rules.${shown.rule}`)} onClose={() => setShown(null)}>
          <ul className="space-y-2">
            {shown.times.map((time, i) => {
              const text = <bdi>{formatDateTime(time, format)}</bdi>;
              const id = shown.auditLogIds[i];
              return (
                <li key={id ?? i}>
                  {id && seesEntries ? (
                    <button type="button" className="text-accent underline" onClick={() => setEntry(id)}>
                      {text}
                    </button>
                  ) : (
                    text
                  )}
                </li>
              );
            })}
          </ul>
          {shown.auditLogIds.length === 0 && <p className="mt-4 text-sm text-muted">{t('suspicious.signInHelp')}</p>}
          <DialogActions>
            <Button variant="secondary" onClick={() => setShown(null)}>
              {t('common:close')}
            </Button>
          </DialogActions>
        </Dialog>
      )}
      {entry && (
        <AuditEntryDialog
          id={entry}
          onClose={() => setEntry(null)}
          onRecord={(entityType, entityId) => void navigate(withQuery('/audit', { entityType, entityId, from: dayIn(format.timeZone, -365) }))}
        />
      )}
    </>
  );
}
