import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useUserNames } from '../users/users';
import { COSTS, documentsKey, documentsPage, documentsPath, KINDS, STATUSES, useOpeningLock, type Kind, type StockDocument } from './documents';
import { DocumentStatus } from './DocumentStatus';
import { OpeningLockSection } from './OpeningLockSection';

/** The opening balances, adjustments or write-offs of a branch, newest first (US-04-09, US-04-11, US-04-13). */
export function DocumentsPage({ kind }: { kind: Kind }) {
  const { t } = useTranslation('stockDocuments');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const userName = useUserNames();
  const canCreate = useCan(KINDS[kind].create);
  const seesCosts = useCan(COSTS);
  const isOpening = kind === 'openingBalances';
  const lock = useOpeningLock(branchId, isOpening);
  const message = useHistoryMessage();
  const { get, set } = useUrlFilters();
  // Opening balances are posted without approval.
  const statuses = STATUSES.filter((s) => KINDS[kind].approve || s === 'Draft' || s === 'Posted');
  const filters = { status: get('status'), page: get('page') };
  const documents = useQuery({
    queryKey: [...documentsKey(branchId, kind), 'list', filters],
    queryFn: () => apiFetch<Page<StockDocument>>(withQuery(documentsPath(branchId, kind), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const page = documentsPage(branchId, kind);
  const isOpen = !isOpening || lock.data?.locked === false;
  return (
    <>
      <PageHeader title={t(`${kind}.title`)} description={t(`${kind}.help`)}>
        {canCreate && isOpen && (
          <>
            {isOpening && (
              <ButtonLink to={`${page}/import`} variant="secondary">
                {t('import.title')}
              </ButtonLink>
            )}
            {kind === 'writeOffs' && <PrefillButton branchId={branchId} />}
            <ButtonLink to={`${page}/new`}>{t(`${kind}.new`)}</ButtonLink>
          </>
        )}
      </PageHeader>
      <div className="mb-4 empty:hidden">{message && <Alert>{t(`messages.${message}`)}</Alert>}</div>
      {isOpening && <OpeningLockSection branchId={branchId} />}
      <div role="search" className="mb-4 max-w-xs">
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {statuses.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
      </div>
      <QueryView query={documents}>
        {(found) => (
          <>
            <DataTable
              caption={t(`${kind}.title`)}
              rows={found.items}
              empty={t(`${kind}.empty`)}
              columns={[
                {
                  header: t('number'),
                  cell: (d) => (
                    <Link to={`${page}/${d.id}`} className="whitespace-nowrap text-accent underline">
                      {d.number ? <bdi dir="ltr">{d.number}</bdi> : t('draftOf', { date: formatDateTime(d.createdAt, format) })}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (d) => <DocumentStatus status={d.status} /> },
                ...(kind === 'writeOffs' ? [{ header: t('type'), cell: (d: StockDocument) => t(`types.${d.writeOffType}`) }] : []),
                { header: t('createdAt'), cell: (d) => <bdi>{formatDateTime(d.createdAt, format)}</bdi> },
                ...(userName ? [{ header: t('createdBy'), cell: (d: StockDocument) => <bdi>{userName(d.createdBy)}</bdi> }] : []),
                { header: t('note'), cell: (d) => <bdi className="line-clamp-2 min-w-32">{d.note}</bdi> },
                { header: t('lineCount'), numeric: true, cell: (d) => formatNumber(d.lineCount, format) },
                ...(seesCosts ? [{ header: t('value'), numeric: true, cell: (d: StockDocument) => <DocumentValue document={d} /> }] : []),
              ]}
            />
            <Pagination page={found} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}

/** The value at cost; the server has none before the document is submitted. */
export function DocumentValue({ document: d }: { document: StockDocument }) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  if (d.value === undefined) return null;
  return d.status === 'Draft' ? <span className="text-sm text-muted">{t('valueLater')}</span> : <bdi>{formatMoney(d.value, format)}</bdi>;
}

/** Starts a write-off with all expired stock (US-04-13-AC3). */
function PrefillButton({ branchId }: { branchId: string }) {
  const { t } = useTranslation('stockDocuments');
  const navigate = useNavigate();
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const prefill = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const { id } = await apiFetch<StockDocument>(`${documentsPath(branchId, 'writeOffs')}/expired-prefill`, { method: 'POST' });
      await navigate(`${documentsPage(branchId, 'writeOffs')}/${id}`, { state: { message: 'prefilled' } });
    } catch (error) {
      setFailure(error);
      setBusy(false);
    }
  };
  return (
    <>
      <Button variant="secondary" busy={busy} onClick={() => void prefill()}>
        {t('prefill')}
      </Button>
      <div className="order-last w-full empty:hidden">
        <ErrorAlert error={failure} />
      </div>
    </>
  );
}
