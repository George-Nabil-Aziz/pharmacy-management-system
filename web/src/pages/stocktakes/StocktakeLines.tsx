import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable, Pagination, type Column, type Page } from '../../ui/DataTable';
import { SearchField, SelectField, TextField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { showExpiry } from '../receipts/receipts';
import { stockPage } from '../stock/stock';
import { CountCell } from './CountCell';
import { CostDialog, ExcludeDialog, FoundDialog } from './LineDialogs';
import { LINE_STATES, momentIn, stocktakesKey, stocktakesPath, type Stocktake, type StocktakeLine } from './stocktakes';

interface Props {
  branchId: string;
  stocktake: Stocktake;
  /** Sees what the system expects. */
  isApprover: boolean;
  /** May enter and change counts. */
  canCount: boolean;
  /** The lines that go back to the counters; null while nothing can be returned. */
  selected: string[] | null;
  onSelect: (lineIds: string[]) => void;
  onChanged: () => unknown;
}

/** The batches to count, with their count, and for approvers with the difference (US-04-24, US-04-25). */
export function StocktakeLines({ branchId, stocktake: s, isApprover, canCount, selected, onSelect, onChanged }: Props) {
  const { t } = useTranslation('stocktakes');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const canOpenBatch = useCan('inventory.batches.read');
  const { get, set } = useUrlFilters();
  const [dialog, setDialog] = useState<{ kind: 'exclude' | 'cost'; line: StocktakeLine } | { kind: 'found' } | null>(null);
  const [time, setTime] = useState('');
  const isCounting = s.status === 'Counting';
  const mayChange = isCounting && canCount;
  const filters = { search: get('search'), state: get('state'), page: get('page'), pageSize: 50 };
  const lines = useQuery({
    queryKey: [...stocktakesKey(branchId), 'lines', s.id, filters],
    queryFn: () => apiFetch<Page<StocktakeLine>>(withQuery(`${stocktakesPath(branchId)}/${s.id}/lines`, filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });

  // A scanner types the barcode and presses Enter before the lines are there. The focus follows when they are.
  const area = useRef<HTMLDivElement>(null);
  const scanned = useRef<string | null>(null);
  const isCurrent = lines.data !== undefined && !lines.isPlaceholderData;
  useEffect(() => {
    if (scanned.current === null || !isCurrent || scanned.current !== filters.search) return;
    scanned.current = null;
    const first = area.current?.querySelector<HTMLInputElement>('[data-count]');
    first?.focus();
    first?.select();
  }, [isCurrent, filters.search, lines.data]);

  const nameOf = (line: StocktakeLine) => `${names(line.medicine).primary} ${line.batchNumber}`;
  const states = LINE_STATES.filter((state) => (state !== 'Different' || isApprover) && (state !== 'Returned' || (isCounting && s.round > 1)));
  const own = { branchId, stocktakeId: s.id, onSaved: onChanged, onClose: () => setDialog(null) };
  const columns: Column<StocktakeLine>[] = [
    ...(selected
      ? [
          {
            header: t('recount.choose'),
            cell: (l: StocktakeLine) => (
              <input
                type="checkbox"
                className="size-4 accent-accent"
                aria-label={t('recount.chooseOne', { name: nameOf(l) })}
                checked={selected.includes(l.id)}
                onChange={(e) => onSelect(e.target.checked ? [...selected, l.id] : selected.filter((id) => id !== l.id))}
              />
            ),
          },
        ]
      : []),
    {
      header: t('medicine'),
      cell: (l) => (
        <>
          <MedicineName medicine={l.medicine} />
          <span className="block text-sm text-muted">
            {l.medicine.strengthText && <bdi dir="ltr">{l.medicine.strengthText} · </bdi>}
            {t('packOf', { size: formatNumber(l.medicine.packSize, format) })}
          </span>
        </>
      ),
    },
    {
      header: t('batch'),
      cell: (l) => (
        <>
          {l.batchId && canOpenBatch ? (
            <Link to={`${stockPage(branchId)}/batches/${l.batchId}`} className="text-accent underline">
              <bdi dir="ltr">{l.batchNumber}</bdi>
            </Link>
          ) : (
            <bdi dir="ltr">{l.batchNumber}</bdi>
          )}
          <span className="mt-1 flex flex-wrap gap-1 empty:hidden">
            {l.isFound && <Badge>{t('added')}</Badge>}
            {l.isReturned && <Badge tone="warning">{t('returned')}</Badge>}
          </span>
          {l.sharesLabel && <span className="block text-sm text-muted">{t('sharesLabel')}</span>}
        </>
      ),
    },
    { header: t('expiry'), cell: (l) => <bdi dir="ltr">{showExpiry(l.expiryDate)}</bdi> },
    {
      header: t('units'),
      cell: (l) => (
        <>
          {l.excludeReason && (
            <p className="mb-1 text-sm">
              <Badge>{t('excluded')}</Badge> {t(`exclusions.${l.excludeReason}`)}
              {l.excludeNote && <bdi className="block text-muted">{l.excludeNote}</bdi>}
            </p>
          )}
          <CountCell branchId={branchId} stocktakeId={s.id} line={l} readOnly={!canCount} name={nameOf(l)} countedAt={() => (time ? momentIn(time, format.timeZone) : null)} onSaved={onChanged} />
        </>
      ),
    },
    ...(isApprover
      ? [
          { header: t('expected'), numeric: true, cell: (l: StocktakeLine) => l.expected !== undefined && formatNumber(l.expected, format) },
          { header: t('difference'), numeric: true, cell: (l: StocktakeLine) => l.variance !== undefined && <Difference units={l.variance} /> },
          {
            header: t('value'),
            numeric: true,
            cell: (l: StocktakeLine) => (
              <>
                {l.varianceValue !== undefined && <bdi>{formatMoney(l.varianceValue, format)}</bdi>}
                {l.isFound && !l.batchId && (isCounting || s.status === 'PendingApproval') && (
                  <Button variant="quiet" aria-label={t('cost.title', { name: nameOf(l) })} onClick={() => setDialog({ kind: 'cost', line: l })}>
                    {t(l.unitCost === undefined ? 'cost.set' : 'cost.change')}
                  </Button>
                )}
              </>
            ),
          },
        ]
      : []),
    ...(mayChange
      ? [
          {
            header: t('actions'),
            cell: (l: StocktakeLine) =>
              l.isOpen && (
                <Button variant="quiet" aria-label={t('exclude.title', { name: nameOf(l) })} onClick={() => setDialog({ kind: 'exclude', line: l })}>
                  {t('exclude.open')}
                </Button>
              ),
          },
        ]
      : []),
  ];
  return (
    <Section
      title={t('lines')}
      actions={
        mayChange && (
          <Button variant="secondary" onClick={() => setDialog({ kind: 'found' })}>
            {t('found.open')}
          </Button>
        )
      }
    >
      <div
        role="search"
        className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3"
        onKeyDown={(e) => {
          const input = e.target as HTMLInputElement;
          if (e.key === 'Enter' && input.type === 'search') scanned.current = input.value.trim();
        }}
      >
        <SearchField label={t('search')} value={filters.search} onSearch={(search) => set({ search })} />
        <SelectField label={t('show')} value={filters.state} onChange={(e) => set({ state: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {states.map((state) => (
            <option key={state} value={state}>
              {t(`lineStates.${state}`)}
            </option>
          ))}
        </SelectField>
        {mayChange && <TextField type="datetime-local" label={t('countedAt')} hint={t('countedAtHint')} value={time} onChange={(e) => setTime(e.target.value)} />}
      </div>
      <div ref={area}>
        <QueryView query={lines}>
          {(page) => (
            <>
              <DataTable caption={t('lines')} rows={page.items} empty={t('noLines')} columns={columns} />
              <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
            </>
          )}
        </QueryView>
      </div>
      {dialog?.kind === 'found' && <FoundDialog {...own} withCost={isApprover} />}
      {dialog?.kind === 'exclude' && <ExcludeDialog {...own} line={dialog.line} name={nameOf(dialog.line)} />}
      {dialog?.kind === 'cost' && <CostDialog {...own} line={dialog.line} name={nameOf(dialog.line)} />}
    </Section>
  );
}

/** More or less than expected, with its sign; the colour is not the only difference. */
function Difference({ units }: { units: number }) {
  const format = useFormatSettings();
  const text = `${units > 0 ? '+' : ''}${formatNumber(units, format)}`;
  return <bdi dir="ltr" className={units === 0 ? '' : units < 0 ? 'font-semibold text-danger' : 'font-semibold'}>{text}</bdi>;
}
