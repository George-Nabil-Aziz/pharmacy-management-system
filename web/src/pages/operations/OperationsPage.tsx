import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { orNull, requiredText, wholeText } from '../../lib/fields';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { useUserNames } from '../users/users';

interface Health {
  status: string;
  version: string;
  dependencies: { name: string; status: string; latencyMs: number; version: string | null }[];
}

interface Job {
  id: string;
  name: string;
  intervalSeconds: number;
  lastStatus: 'Succeeded' | 'Failed' | null;
  lastStartedAt: string | null;
  lastDurationMs: number | null;
  nextRunAt: string | null;
  failuresLast24Hours: number;
  retryRequested: boolean;
  canRetry: boolean;
  lastFailure: { id: string; startedAt: string; error: string } | null;
}

interface BackupRun {
  id: string;
  startedAt: string;
  finishedAt: string;
  status: 'Succeeded' | 'Failed';
  label: string | null;
  sizeBytes: number | null;
  problem: string | null;
}

interface Backups {
  lastSuccessful: BackupRun | null;
  latestRuns: BackupRun[];
  everyMinutes: number | null;
  isOverdue: boolean;
  wal: { isArchiving: boolean; lagSeconds: number | null; isLate: boolean };
  lastPassedDrillAt: string | null;
  isDrillOverdue: boolean;
}

interface Drill {
  id: string;
  performedAt: string;
  performedBy: string;
  backupUsedAt: string;
  targetEnvironment: string;
  measuredRtoMinutes: number;
  result: 'Passed' | 'Failed';
  notes: string | null;
}

const KEY = ['org', 'operations'];
const TONES: Record<string, 'good' | 'warning' | 'danger' | 'neutral'> = { Healthy: 'good', Degraded: 'warning', Unhealthy: 'danger', NotConfigured: 'neutral', Succeeded: 'good', Passed: 'good', Failed: 'danger' };
const REFRESH = 30_000; // as often as the server looks at its jobs

/** What the owner has to know about the server: is everything running, are there backups, and can they be restored (US-10-24). */
export function OperationsPage() {
  const { t } = useTranslation('operations');
  return (
    <>
      <PageHeader title={t('title')} description={t('help')} />
      <HealthSection />
      <BackupSection />
      <DrillSection />
      <JobSection />
    </>
  );
}

function useFormats() {
  const format = useFormatSettings();
  return { time: (value: string) => <bdi>{formatDateTime(value, format)}</bdi>, number: (value: number) => formatNumber(value, format) };
}

function HealthSection() {
  const { t } = useTranslation('operations');
  const { number } = useFormats();
  const health = useQuery({ queryKey: [...KEY, 'health'], queryFn: () => apiFetch<Health>('/platform/health'), staleTime: 0, refetchInterval: REFRESH });
  return (
    <Section title={t('health.title')}>
      <QueryView query={health}>
        {({ status, version, dependencies }) => (
          <>
            {status !== 'Healthy' && (
              <div className="mb-3">
                <Alert tone={status === 'Unhealthy' ? 'danger' : 'warning'}>{t(`health.${status}`)}</Alert>
              </div>
            )}
            <Facts
              items={[
                { label: t('health.version'), value: <bdi dir="ltr">{version}</bdi> },
                ...dependencies.map((d) => ({
                  label: t(`health.names.${d.name}`),
                  value: (
                    <span className="flex flex-wrap items-center gap-2">
                      <Badge tone={TONES[d.status]}>{t(`health.statuses.${d.status}`)}</Badge>
                      {d.status !== 'NotConfigured' && <span className="text-sm text-muted">{t('health.latency', { value: number(d.latencyMs) })}</span>}
                      {d.version && (
                        <bdi dir="ltr" className="text-sm text-muted">
                          {d.version}
                        </bdi>
                      )}
                    </span>
                  ),
                })),
              ]}
            />
          </>
        )}
      </QueryView>
    </Section>
  );
}

function BackupSection() {
  const { t } = useTranslation('operations');
  const { time, number } = useFormats();
  const backups = useQuery({ queryKey: [...KEY, 'backups'], queryFn: () => apiFetch<Backups>('/platform/backups'), staleTime: 0, refetchInterval: REFRESH });
  const size = (bytes: number | null) => (bytes === null ? '' : t('backups.megabytes', { value: number(Math.max(0.1, Math.round(bytes / 104_857.6) / 10)) }));
  return (
    <Section title={t('backups.title')}>
      <QueryView query={backups}>
        {({ lastSuccessful: last, latestRuns, everyMinutes, isOverdue, wal, isDrillOverdue }) => (
          <div className="space-y-4">
            {isOverdue && <Alert tone="danger">{t(last ? 'backups.overdue' : 'backups.none')}</Alert>}
            {!isOverdue && last?.problem && <Alert tone="warning">{t('backups.problem')}</Alert>}
            {wal.isLate && <Alert tone="warning">{t('backups.walLate')}</Alert>}
            {isDrillOverdue && <Alert tone="warning">{t('drills.overdue')}</Alert>}
            <Facts
              items={[
                { label: t('backups.last'), value: last ? time(last.finishedAt) : t('backups.never') },
                ...(last ? [{ label: t('backups.size'), value: size(last.sizeBytes) }] : []),
                ...(everyMinutes === null ? [] : [{ label: t('backups.every'), value: t('minutes', { value: number(everyMinutes) }) }]),
                { label: t('backups.wal'), value: wal.isArchiving ? (wal.lagSeconds === null ? t('backups.walNothing') : t('backups.walLag', { value: number(Math.round(wal.lagSeconds / 60)) })) : t('backups.walOff') },
              ]}
            />
            <DataTable
              caption={t('backups.latest')}
              rows={latestRuns}
              empty={t('backups.empty')}
              columns={[
                { header: t('time'), cell: (r) => time(r.startedAt) },
                { header: t('result'), cell: (r) => <Badge tone={TONES[r.status]}>{t(`results.${r.status}`)}</Badge> },
                { header: t('backups.size'), numeric: true, cell: (r) => size(r.sizeBytes) },
                { header: t('details'), cell: (r) => <Technical text={r.problem ?? r.label} /> },
              ]}
            />
          </div>
        )}
      </QueryView>
    </Section>
  );
}

/** A message of the server is English, whatever the language of the page. */
function Technical({ text }: { text: string | null }) {
  return (
    <bdi dir="ltr" className="block min-w-40 text-sm break-words">
      {text}
    </bdi>
  );
}

function DrillSection() {
  const { t } = useTranslation('operations');
  const { time, number } = useFormats();
  const { get, set } = useUrlFilters();
  const page = get('page');
  const userName = useUserNames();
  const canManage = useCan('settings.operations.manage');
  const [open, setOpen] = useState(false);
  const drills = useQuery({ queryKey: [...KEY, 'drills', page], queryFn: () => apiFetch<Page<Drill>>(withQuery('/platform/restore-drills', { page, pageSize: 10 })), staleTime: 0 });
  return (
    <Section title={t('drills.title')} actions={canManage && <Button onClick={() => setOpen(true)}>{t('drills.record')}</Button>}>
      <p className="mb-3 text-muted">{t('drills.help')}</p>
      <QueryView query={drills}>
        {(list) => (
          <>
            <DataTable
              caption={t('drills.title')}
              rows={list.items}
              empty={t('drills.empty')}
              columns={[
                { header: t('time'), cell: (d) => time(d.performedAt) },
                { header: t('result'), cell: (d) => <Badge tone={TONES[d.result]}>{t(`results.${d.result}`)}</Badge> },
                { header: t('drills.duration'), numeric: true, cell: (d) => t('minutes', { value: number(d.measuredRtoMinutes) }) },
                { header: t('drills.backup'), cell: (d) => time(d.backupUsedAt) },
                { header: t('drills.target'), cell: (d) => <bdi>{d.targetEnvironment}</bdi> },
                { header: t('drills.by'), cell: (d) => <bdi>{userName?.(d.performedBy)}</bdi> },
                { header: t('drills.notes'), cell: (d) => <bdi>{d.notes}</bdi> },
              ]}
            />
            <Pagination page={list} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
      {open && <DrillDialog onClose={() => setOpen(false)} />}
    </Section>
  );
}

const moment = z.string().min(1, 'COMMON.REQUIRED');
const drillSchema = z.object({
  performedAt: moment,
  backupUsedAt: moment,
  targetEnvironment: requiredText.max(100, 'COMMON.TOO_LONG'),
  measuredRtoMinutes: wholeText(0, 100_000).refine((v) => v !== '', 'COMMON.REQUIRED'),
  result: z.enum(['Passed', 'Failed']),
  notes: z.string().trim().max(1000, 'COMMON.TOO_LONG'),
});

function DrillDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation('operations');
  const queries = useQueryClient();
  const { field, onSubmit, failure, busy } = useApiForm(drillSchema, { performedAt: '', backupUsedAt: '', targetEnvironment: '', measuredRtoMinutes: '', result: 'Passed', notes: '' }, async (values) => {
    const body = { ...values, performedAt: new Date(values.performedAt).toISOString(), backupUsedAt: new Date(values.backupUsedAt).toISOString(), measuredRtoMinutes: Number(values.measuredRtoMinutes), notes: orNull(values.notes) };
    await apiFetch('/platform/restore-drills', { method: 'POST', body });
    await queries.invalidateQueries({ queryKey: KEY });
    onClose();
  });
  return (
    <FormDialog title={t('drills.record')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <TextField type="datetime-local" label={t('drills.performedAt')} {...field('performedAt')} />
      <TextField type="datetime-local" label={t('drills.backup')} hint={t('drills.backupHint')} {...field('backupUsedAt')} />
      <TextField label={t('drills.target')} hint={t('drills.targetHint')} dir="auto" autoComplete="off" {...field('targetEnvironment')} />
      <TextField label={t('drills.minutes')} hint={t('drills.minutesHint')} inputMode="numeric" autoComplete="off" {...field('measuredRtoMinutes')} />
      <SelectField label={t('result')} {...field('result')}>
        <option value="Passed">{t('results.Passed')}</option>
        <option value="Failed">{t('results.Failed')}</option>
      </SelectField>
      <TextAreaField label={t('drills.notes')} dir="auto" {...field('notes')} />
    </FormDialog>
  );
}

function JobSection() {
  const { t } = useTranslation('operations');
  const { time, number } = useFormats();
  const canManage = useCan('settings.operations.manage');
  const jobs = useQuery({ queryKey: [...KEY, 'jobs'], queryFn: () => apiFetch<{ items: Job[] }>('/platform/jobs'), staleTime: 0, refetchInterval: REFRESH });
  const retry = useMutation({ mutationFn: (run: string) => apiFetch(`/platform/jobs/runs/${run}/retry`, { method: 'POST' }), onSettled: () => jobs.refetch() });
  const every = (seconds: number) =>
    seconds <= 30 ? t('jobs.always') : seconds < 3600 ? t('minutes', { value: number(Math.round(seconds / 60)) }) : t('jobs.hours', { value: number(Math.round(seconds / 3600)) });
  return (
    <Section title={t('jobs.title')}>
      <p className="mb-3 text-muted">{t('jobs.help')}</p>
      <ErrorAlert error={retry.error} />
      <QueryView query={jobs}>
        {({ items }) => (
          <DataTable
            caption={t('jobs.title')}
            rows={items}
            empty=""
            columns={[
              { header: t('jobs.name'), cell: (j) => t(`names.${j.name}`) },
              {
                header: t('jobs.last'),
                cell: (j) => (
                  <>
                    {j.lastStatus ? <Badge tone={TONES[j.lastStatus]}>{t(`results.${j.lastStatus}`)}</Badge> : t('jobs.never')}
                    {j.lastStartedAt && <span className="mt-1 block text-sm whitespace-nowrap">{time(j.lastStartedAt)}</span>}
                    {j.lastStatus === 'Failed' && j.lastFailure && <Technical text={j.lastFailure.error} />}
                    {canManage && j.lastFailure && (j.canRetry || j.retryRequested) && (
                      <Button variant="secondary" className="mt-2" disabled={j.retryRequested} busy={retry.isPending && retry.variables === j.lastFailure.id} aria-label={t('jobs.retryOf', { name: t(`names.${j.name}`) })} onClick={() => retry.mutate(j.lastFailure!.id)}>
                        {t(j.retryRequested ? 'jobs.requested' : 'jobs.retry')}
                      </Button>
                    )}
                  </>
                ),
              },
              { header: t('jobs.failures'), numeric: true, cell: (j) => number(j.failuresLast24Hours) },
              { header: t('jobs.duration'), numeric: true, cell: (j) => j.lastDurationMs !== null && t('jobs.seconds', { value: number(Math.round(j.lastDurationMs / 100) / 10) }) },
              { header: t('jobs.every'), cell: (j) => every(j.intervalSeconds) },
              { header: t('jobs.next'), cell: (j) => (j.intervalSeconds > 30 && j.nextRunAt ? time(j.nextRunAt) : t('jobs.soon')) },
            ]}
          />
        )}
      </QueryView>
    </Section>
  );
}
