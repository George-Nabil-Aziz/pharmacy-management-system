import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { useUserNames } from '../users/users';

interface Verification {
  id: string;
  trigger: 'Scheduled' | 'OnDemand';
  full: boolean;
  requestedBy: string | null;
  result: 'Running' | 'Passed' | 'Failed';
  entriesChecked: number;
  firstFailingSequence: number | null;
  failureReason: 'HashMismatch' | 'BrokenLink' | 'SequenceGap' | 'HeadMismatch' | 'UnsealedBacklog' | null;
  startedAt: string;
}

interface ChainState {
  lastSequence: number;
  lastHash: string | null;
  lastSealedAt: string | null;
  unsealed: number;
}

const CHECKS = '/audit/chain/verifications';
const TONES = { Running: 'neutral', Passed: 'good', Failed: 'danger' } as const;

/** Whether the audit log was changed outside the application: the checks of every night, and one on demand (US-10-03). */
export function ChainPage() {
  const { t } = useTranslation('audit');
  const format = useFormatSettings();
  const userName = useUserNames();
  const { get, set } = useUrlFilters();
  const page = get('page');
  const [failure, setFailure] = useState<unknown>(null);
  const [starting, setStarting] = useState(false);
  const checks = useQuery({
    queryKey: ['org', 'auditChain', 'checks', page],
    queryFn: () => apiFetch<Page<Verification>>(withQuery(CHECKS, { page })),
    placeholderData: keepPreviousData,
    staleTime: 0,
    refetchInterval: (query) => (query.state.data?.items.some((c) => c.result === 'Running') ? 5000 : false), // the server starts it within half a minute
  });
  const running = checks.data?.items.some((c) => c.result === 'Running') ?? false;
  const state = useQuery({ queryKey: ['org', 'auditChain', 'state', running], queryFn: () => apiFetch<ChainState>('/audit/chain'), staleTime: 0 });
  const start = async () => {
    setStarting(true);
    setFailure(null);
    try {
      await apiFetch(CHECKS, { method: 'POST', body: { full: true } });
    } catch (error) {
      setFailure(error);
    }
    await checks.refetch();
    setStarting(false);
  };
  return (
    <>
      <PageHeader title={t('chain.title')} description={t('chain.help')}>
        <ButtonLink to="/audit" variant="secondary">
          {t('title')}
        </ButtonLink>
        <Button busy={starting || running} onClick={() => void start()}>
          {t('chain.start')}
        </Button>
      </PageHeader>
      <div className="mb-4 space-y-4 empty:hidden">
        <ErrorAlert error={failure} />
        {running && <Alert>{t('chain.running')}</Alert>}
      </div>
      <QueryView query={state}>
        {({ lastSequence, lastHash, lastSealedAt, unsealed }) => (
          <Section title={t('chain.state')}>
            <Facts
              items={[
                { label: t('chain.entries'), value: formatNumber(lastSequence, format) },
                { label: t('chain.unsealed'), value: formatNumber(unsealed, format) },
                ...(lastSealedAt ? [{ label: t('chain.lastSealedAt'), value: <bdi>{formatDateTime(lastSealedAt, format)}</bdi> }] : []),
                ...(lastHash
                  ? [
                      {
                        label: t('chain.hash'),
                        value: (
                          <>
                            <code dir="ltr" className="text-sm break-all select-all">
                              {lastHash}
                            </code>
                            <span className="block text-sm text-muted">{t('chain.hashHelp')}</span>
                          </>
                        ),
                      },
                    ]
                  : []),
              ]}
            />
          </Section>
        )}
      </QueryView>
      <Section title={t('chain.checks')}>
        <QueryView query={checks}>
          {(list) => (
            <>
              <DataTable
                caption={t('chain.checks')}
                rows={list.items}
                empty={t('chain.empty')}
                columns={[
                  { header: t('time'), cell: (c) => <bdi>{formatDateTime(c.startedAt, format)}</bdi> },
                  { header: t('chain.by'), cell: (c) => (c.requestedBy === null ? t('system') : <bdi>{userName?.(c.requestedBy) ?? t('unknownActor')}</bdi>) },
                  { header: t('chain.range'), cell: (c) => t(c.full ? 'chain.full' : 'chain.sinceLast') },
                  { header: t('chain.checked'), numeric: true, cell: (c) => formatNumber(c.entriesChecked, format) },
                  {
                    header: t('outcome'),
                    cell: (c) => (
                      <>
                        <Badge tone={TONES[c.result]}>{t(`chain.results.${c.result}`)}</Badge>
                        {c.failureReason && <span className="mt-1 block text-sm">{t(`chain.reasons.${c.failureReason}`, { sequence: c.firstFailingSequence === null ? '' : formatNumber(c.firstFailingSequence, format) })}</span>}
                      </>
                    ),
                  },
                ]}
              />
              <Pagination page={list} onPage={(number) => set({ page: String(number) })} />
            </>
          )}
        </QueryView>
      </Section>
    </>
  );
}
