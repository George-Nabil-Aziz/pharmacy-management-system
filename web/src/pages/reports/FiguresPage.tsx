import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { dayIn, formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { REBUILD_STATUSES, reportsKey, reportsPath } from './reports';
import { Amount } from './ReportTable';

interface FiguresState {
  updatedUntil: string | null;
  lastNightCheck: string | null;
  differences: { businessDate: string; metric: string; stored: number; calculated: number; foundAt: string }[];
  rebuild: { id: string; from: string; to: string; status: (typeof REBUILD_STATUSES)[number]; changedDays: number | null; requestedAt: string; requestedByName: string } | null;
}

const schema = z.object({ from: z.string().min(1, 'COMMON.REQUIRED'), to: z.string().min(1, 'COMMON.REQUIRED') });

/** The stored figures of each day: when they were updated, what the nightly check corrected, and a new calculation (US-09-02). */
export function FiguresPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const path = `${reportsPath(branchId)}/projections`;
  const keyFor = useIdempotencyKey();
  const state = useQuery({
    queryKey: [...reportsKey(branchId), 'projections'],
    queryFn: () => apiFetch<FiguresState>(path),
    staleTime: 0,
    refetchInterval: (query) => (['Queued', 'Running'].includes(query.state.data?.rebuild?.status ?? '') ? 5_000 : false),
  });
  const today = dayIn(format.timeZone);
  const { field, onSubmit, failure, busy } = useApiForm(schema, { from: today, to: today }, async (body) => {
    await apiFetch(`${path}/rebuild`, { method: 'POST', body, idempotencyKey: keyFor({ body, after: state.data?.rebuild?.id }) });
    await state.refetch();
  });
  return (
    <>
      <PageHeader title={t('figures.title')} description={t('figures.help')} />
      <QueryView query={state}>
        {(s) => (
          <>
            <div className="mb-8">
              <Facts
                items={[
                  { label: t('figures.updatedUntil'), value: s.updatedUntil ? <bdi>{formatDateTime(s.updatedUntil, format)}</bdi> : t('figures.never') },
                  { label: t('figures.lastNightCheck'), value: s.lastNightCheck ? <bdi>{formatDate(s.lastNightCheck, format)}</bdi> : t('figures.never') },
                  ...(s.rebuild
                    ? [
                        {
                          label: t('figures.lastRebuild'),
                          value: (
                            <span role="status">
                              {t('figures.rebuildOf', { from: formatDate(s.rebuild.from, format), to: formatDate(s.rebuild.to, format), status: t(`figures.statuses.${s.rebuild.status}`) })}
                              {s.rebuild.changedDays !== null && <span className="block">{t('figures.changedDays', { days: formatNumber(s.rebuild.changedDays, format) })}</span>}
                            </span>
                          ),
                        },
                      ]
                    : []),
                ]}
              />
            </div>
            <Section title={t('figures.differences')}>
              <DataTable
                caption={t('figures.differences')}
                rows={s.differences.map((d, i) => ({ ...d, id: String(i) }))}
                empty={t('figures.none')}
                columns={[
                  { header: t('date'), cell: (d) => <bdi>{formatDate(d.businessDate, format)}</bdi> },
                  { header: t('figures.metric'), cell: (d) => <bdi dir="ltr">{d.metric}</bdi> },
                  { header: t('figures.stored'), numeric: true, cell: (d) => <Amount value={d.stored} /> },
                  { header: t('figures.calculated'), numeric: true, cell: (d) => <Amount value={d.calculated} /> },
                  { header: t('figures.foundAt'), cell: (d) => <bdi>{formatDateTime(d.foundAt, format)}</bdi> },
                ]}
              />
            </Section>
            <Section title={t('figures.rebuild')}>
              <form noValidate className="max-w-xl space-y-4" onSubmit={onSubmit}>
                <p className="text-muted">{t('figures.rebuildHelp')}</p>
                <ErrorAlert error={failure} />
                <div className="grid items-start gap-4 sm:grid-cols-2">
                  <TextField label={t('from')} type="date" max={today} {...field('from')} />
                  <TextField label={t('to')} type="date" max={today} {...field('to')} />
                </div>
                <Button type="submit" variant="secondary" busy={busy}>
                  {t('figures.rebuild')}
                </Button>
              </form>
            </Section>
          </>
        )}
      </QueryView>
    </>
  );
}
