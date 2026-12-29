import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetchWithEtag, hasCode } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts } from '../../ui/Section';
import { categoryPaths, useCategories } from '../catalog/catalog';
import { REASON, stockKey } from '../stock/stock';
import { useUserNames } from '../users/users';
import { StocktakeLines } from './StocktakeLines';
import { StocktakeStatus } from './StocktakeStatus';
import { stocktakesKey, stocktakesPath, useLinesChanged, type NamedLine, type Stocktake } from './stocktakes';

/** One stocktake from its draft to the approval (US-04-23, US-04-24, US-04-25). */
export function StocktakePage() {
  const { branchId, stocktakeId } = useParams() as { branchId: string; stocktakeId: string };
  const { query, reload, refresh, saved } = useRecord<Stocktake>([...stocktakesKey(branchId), 'detail', stocktakeId], `${stocktakesPath(branchId)}/${stocktakeId}`);
  return <QueryView query={query}>{(record) => <Detail branchId={branchId} record={record} onReload={reload} onRefresh={refresh} onSaved={saved} />}</QueryView>;
}

interface Props {
  branchId: string;
  record: Versioned<Stocktake>;
  onReload: () => Promise<unknown>;
  onRefresh: () => Promise<unknown>;
  onSaved: (record: Versioned<Stocktake>) => void;
}

type Step = 'start' | 'submit' | 'approve' | 'return' | 'cancel';

function Detail({ branchId, record: { data: s, etag }, onReload, onRefresh, onSaved }: Props) {
  const { t } = useTranslation('stocktakes');
  const format = useFormatSettings();
  const isApprover = useCan('inventory.stocktakes.approve');
  const canCount = useCan('inventory.stocktakes.manage');
  const userName = useUserNames();
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  const linesChanged = useLinesChanged(branchId, s.id);
  const { set } = useUrlFilters();
  const [step, setStep] = useState<Step | null>(null);
  const [done, setDone] = useState<Step | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const [selected, setSelected] = useState<string[]>([]);
  const isPending = s.status === 'PendingApproval';
  const isRunning = s.status === 'Draft' || s.status === 'Counting' || isPending;
  const title = s.number ?? t('draftOf', { date: formatDate(s.createdAt, format) });

  const open = (next: Step) => {
    setDone(null);
    setFailure(null);
    setStep(next);
  };
  const send = async (path: string, body?: unknown, idempotencyKey?: string) => {
    onSaved(await apiFetchWithEtag<Stocktake>(`${stocktakesPath(branchId)}/${s.id}/${path}`, { method: 'POST', body, ifMatch: etag ?? undefined, idempotencyKey }));
    setStep(null);
    setDone(step);
    setSelected([]);
    set({ state: '', search: '' });
    void linesChanged();
    if (path === 'approve') void queries.invalidateQueries({ queryKey: stockKey(branchId) });
  };
  /** Errors that name lines are shown on the page, where the lines are. */
  const sendOrShow = async (path: string, idempotencyKey?: string) => {
    try {
      await send(path, undefined, idempotencyKey);
    } catch (error) {
      if (!Array.isArray((error as { extensions?: { lines?: unknown } }).extensions?.lines)) throw error;
      setFailure(error);
      if (hasCode(error, 'INVENTORY.STOCKTAKE_INCOMPLETE')) set({ state: 'Open', search: '' });
      if (hasCode(error, 'INVENTORY.STOCKTAKE_VARIANCE_CONFLICT')) setSelected((error.extensions.lines as NamedLine[]).map((l) => l.lineId));
    }
  };
  const close = () => setStep(null);
  const reloadAndClose = async () => {
    await onReload();
    void linesChanged();
    close();
  };
  const moment = (at: string, by: string | null) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi>
      {by && userName && (
        <span className="block">
          <bdi>{userName(by)}</bdi>
        </span>
      )}
    </>
  );
  const confirm = { onClose: close, onReload: reloadAndClose };
  return (
    <>
      <PageHeader title={title} description={<StocktakeStatus status={s.status} />}>
        {isRunning && canCount && (
          <Button variant="secondary" onClick={() => open('cancel')}>
            {t('cancel.open')}
          </Button>
        )}
        {s.status === 'Draft' && canCount && <Button onClick={() => open('start')}>{t('start.open')}</Button>}
        {s.status === 'Counting' && canCount && <Button onClick={() => open('submit')}>{t('submit.open')}</Button>}
        {isPending && isApprover && (
          <Button variant="secondary" disabled={selected.length === 0} onClick={() => open('return')}>
            {t('recount.open', { count: formatNumber(selected.length, format) })}
          </Button>
        )}
        {isPending && isApprover && !s.needsAnotherPerson && <Button onClick={() => open('approve')}>{t('approve.open')}</Button>}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        {done && <Alert>{t(`messages.${done}`)}</Alert>}
        <ErrorAlert error={failure} />
        <NamedLines error={failure} />
        {s.status === 'Draft' && canCount && <Alert>{t('draftHelp')}</Alert>}
        {s.status === 'Counting' && s.round > 1 && (
          <Alert tone="warning">
            <p>{t('recount.wanted', { reason: s.recountReason ?? '' })}</p>
            <Button variant="secondary" className="mt-3 text-ink" onClick={() => set({ state: 'Returned', search: '' })}>
              {t('recount.show')}
            </Button>
          </Alert>
        )}
        {isPending && !isApprover && <Alert>{t('waiting')}</Alert>}
        {isPending && isApprover && s.needsAnotherPerson && <Alert tone="warning">{t('needsAnotherPerson')}</Alert>}
        {isPending && isApprover && Boolean(s.totals?.withoutCost) && <Alert tone="warning">{t('withoutCost', { count: formatNumber(s.totals!.withoutCost, format) })}</Alert>}
      </div>
      <div className="mb-8">
        <Facts
          items={[
            { label: t('type'), value: t(`types.${s.type}`) },
            ...(s.type === 'Cycle' ? [{ label: t('scope'), value: <Scope stocktake={s} /> }] : []),
            ...(s.startedAt ? [{ label: t('startedAt'), value: moment(s.startedAt, s.startedBy) }] : []),
            ...(s.startedAt ? [{ label: t('progress'), value: t('progressOf', { done: formatNumber(s.lineCount - s.openCount, format), total: formatNumber(s.lineCount, format), excluded: formatNumber(s.excludedCount, format) }) }] : []),
            ...(s.submittedAt ? [{ label: t('submittedAt'), value: moment(s.submittedAt, s.submittedBy) }] : []),
            ...(s.approvedAt ? [{ label: t('approvedAt'), value: moment(s.approvedAt, s.approvedBy) }] : []),
            ...(s.cancelledAt ? [{ label: t('cancelledAt'), value: moment(s.cancelledAt, s.cancelledBy) }] : []),
            ...(s.cancelReason ? [{ label: t('common:reason'), value: <bdi>{s.cancelReason}</bdi> }] : []),
            ...(s.totals
              ? [
                  { label: t('differences'), value: formatNumber(s.totals.lines, format) },
                  { label: t('surplus'), value: <bdi>{formatMoney(s.totals.surplus, format)}</bdi> },
                  { label: t('shortage'), value: <bdi>{formatMoney(s.totals.shortage, format)}</bdi> },
                ]
              : []),
            ...(s.note ? [{ label: t('note'), value: <bdi className="whitespace-pre-line">{s.note}</bdi> }] : []),
          ]}
        />
      </div>
      {s.startedAt && (
        <StocktakeLines
          branchId={branchId}
          stocktake={s}
          isApprover={isApprover}
          canCount={canCount}
          selected={isPending && isApprover ? selected : null}
          onSelect={setSelected}
          onChanged={() => Promise.all([linesChanged(), onRefresh()])}
        />
      )}
      {step === 'start' && (
        <ConfirmDialog {...confirm} title={t('start.open')} confirmLabel={t('start.confirm')} onConfirm={() => send('start')}>
          <p>{t('start.help')}</p>
        </ConfirmDialog>
      )}
      {step === 'submit' && (
        <ConfirmDialog {...confirm} title={t('submit.open')} confirmLabel={t('submit.confirm')} onConfirm={() => sendOrShow('submit')}>
          <p>{t('submit.help')}</p>
        </ConfirmDialog>
      )}
      {step === 'approve' && (
        <ConfirmDialog {...confirm} title={t('approve.open')} confirmLabel={t('approve.confirm')} onConfirm={() => sendOrShow('approve', keyFor({ id: s.id, etag }))}>
          <p>{t('approve.summary', { count: formatNumber(s.totals?.lines ?? 0, format), surplus: formatMoney(s.totals?.surplus ?? 0, format), shortage: formatMoney(s.totals?.shortage ?? 0, format) })}</p>
          <p className="text-muted">{t('approve.help')}</p>
        </ConfirmDialog>
      )}
      {step === 'return' && (
        <ReasonDialog title={t('recount.title')} submitLabel={t('recount.confirm')} rule={REASON} onClose={close} onSubmit={(reason) => send('return-for-recount', { lineIds: selected, reason })}>
          <p>{t('recount.help')}</p>
        </ReasonDialog>
      )}
      {step === 'cancel' && (
        <ReasonDialog title={t('cancel.open')} submitLabel={t('cancel.confirm')} danger rule={REASON} onClose={close} onSubmit={(reason) => send('cancel', { reason })}>
          <p>{t('cancel.help')}</p>
        </ReasonDialog>
      )}
    </>
  );
}

function Scope({ stocktake }: { stocktake: Stocktake }) {
  const names = useMedicineNames();
  const language = usePreferences((s) => s.language);
  const paths = categoryPaths(useCategories().data ?? [], language);
  return (
    <ul>
      {[...(stocktake.categoryIds ?? []).map((id) => ({ id, name: paths.get(id) })), ...(stocktake.medicines ?? []).map((m) => ({ id: m.id, name: names(m).primary }))].map((x) => (
        <li key={x.id}>
          <bdi>{x.name}</bdi>
        </li>
      ))}
    </ul>
  );
}

/** The batches that an answer of the server names. */
function NamedLines({ error }: { error: unknown }) {
  const lines = (error as { extensions?: { lines?: NamedLine[] } } | null)?.extensions?.lines;
  if (!lines) return null;
  return (
    <p>
      {lines.map((l, i) => (
        <span key={l.lineId}>
          {i > 0 && ' · '}
          <bdi dir="ltr">{l.batchNumber}</bdi>
        </span>
      ))}
    </p>
  );
}
