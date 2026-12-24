import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useImperativeHandle, useRef, useState, type KeyboardEvent, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useDelayed } from '../../lib/useDelayed';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { PosMedicine } from '../../stores/cart';
import { Badge } from '../../ui/Badge';
import { control, FieldFrame } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { showExpiry } from '../receipts/receipts';
import { posKey, posPath, useStockText } from './pos';

const MIN_LENGTH = 2;

export interface PosSearchHandle {
  focus: () => void;
  /** Shows the results for a text, for example an unknown barcode. */
  search: (text: string) => void;
}

/** Search by name, active ingredient or barcode with price and stock (US-06-01). The arrows and Enter choose; the focus stays here for the next item. */
export function PosSearch({ branchId, disabled, onPick, ref }: { branchId: string; disabled: boolean; onPick: (medicine: PosMedicine) => void; ref: Ref<PosSearchHandle> }) {
  const { t } = useTranslation('pos');
  const id = useId();
  const queries = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const latest = useRef(''); // what is typed now, for an answer that arrives later
  const [typed, setTyped] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const text = useDelayed(typed.trim());
  const tooShort = text.length < MIN_LENGTH;
  const search = (q: string) => ({
    queryKey: [...posKey(branchId), 'search', q],
    queryFn: async () => (await apiFetch<{ items: PosMedicine[] }>(withQuery(`${posPath(branchId)}/medicines/search`, { q }))).items,
    staleTime: 0, // stock changes with every sale
  });
  const found = useQuery({ ...search(text), enabled: open && !tooShort });
  const results = (!tooShort && found.data) || [];

  const type = (value: string) => {
    latest.current = value;
    setTyped(value);
    setOpen(value.trim() !== '');
    setActive(0);
  };
  useImperativeHandle(ref, () => ({
    focus: () => input.current?.focus(),
    search: (value) => {
      type(value);
      input.current?.focus();
    },
  }));

  const pick = (medicine: PosMedicine) => {
    onPick(medicine);
    if (medicine.sellableQuantity > 0) type('');
  };
  /** Enter may come before the list: then the search runs at once and takes the only match. */
  const pickActive = async () => {
    const wanted = latest.current.trim();
    if (wanted === text && !found.isPending) {
      if (results[active]) pick(results[active]);
      return;
    }
    if (wanted.length < MIN_LENGTH) return;
    const matches = await queries.fetchQuery(search(wanted)).catch(() => []); // the list shows the failure
    if (matches.length === 1 && latest.current.trim() === wanted) pick(matches[0]);
  };
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      if (open) void pickActive();
    } else if (e.key === 'Escape' && typed !== '') {
      e.preventDefault();
      type('');
    } else if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && open) {
      e.preventDefault();
      if (results.length > 0) setActive((active + (e.key === 'ArrowDown' ? 1 : results.length - 1)) % results.length);
    }
  };

  return (
    <FieldFrame id={id} label={t('search')} hint={t('searchHint')}>
      <div className="relative">
        <input
          ref={input}
          id={id}
          role="combobox"
          autoComplete="off"
          autoFocus
          dir="auto"
          maxLength={100}
          disabled={disabled}
          aria-expanded={open}
          aria-controls={`${id}-list`}
          aria-autocomplete="list"
          aria-activedescendant={open && results[active] ? `${id}-${active}` : undefined}
          aria-describedby={`${id}-note`}
          placeholder={t('searchPlaceholder')}
          className={`${control} py-3 text-lg`}
          value={typed}
          onChange={(e) => type(e.target.value)}
          onFocus={() => setOpen(typed.trim() !== '')}
          onKeyDown={onKeyDown}
          onBlur={() => setOpen(false)}
        />
        {open && (
          <div className="absolute z-10 mt-1 max-h-96 w-full overflow-y-auto rounded-md border border-line bg-surface shadow-lg">
            <ul id={`${id}-list`} role="listbox" aria-label={t('search')}>
              {results.map((m, i) => (
                <li
                  key={m.id}
                  id={`${id}-${i}`}
                  ref={(li) => void (i === active && li?.scrollIntoView?.({ block: 'nearest' }))}
                  role="option"
                  aria-selected={i === active}
                  aria-disabled={m.sellableQuantity <= 0}
                  className={`px-3 py-2 ${m.sellableQuantity <= 0 ? 'cursor-not-allowed' : 'cursor-pointer'} ${i === active ? 'bg-accent-soft' : ''}`}
                  onMouseDown={(e) => e.preventDefault()} // the input keeps the focus
                  onMouseEnter={() => setActive(i)}
                  onClick={() => pick(m)}
                >
                  <Result medicine={m} />
                </li>
              ))}
            </ul>
            {results.length === 0 && (
              <p role="status" className="px-3 py-2 text-muted">
                {t(tooShort ? 'common:typeToSearch' : found.isPending ? 'common:loading' : found.isError ? 'common:listFailed' : 'common:noMatches')}
              </p>
            )}
          </div>
        )}
      </div>
    </FieldFrame>
  );
}

function Result({ medicine: m }: { medicine: PosMedicine }) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const stockText = useStockText();
  const form = localName({ nameEn: m.dosageFormNameEn, nameAr: m.dosageFormNameAr }, format.language);
  return (
    <div className="flex flex-wrap items-start justify-between gap-x-6 gap-y-1">
      <div className="min-w-0">
        <MedicineName medicine={m} />
        <p className="text-sm text-muted">
          {m.strengthText && (
            <>
              <bdi dir="ltr">{m.strengthText}</bdi> ·{' '}
            </>
          )}
          <bdi>{form}</bdi> · {t('packOf', { size: formatNumber(m.packSize, format) })}
        </p>
        <p className="mt-1 flex flex-wrap gap-2 empty:hidden">
          <ClassBadges medicine={m} />
        </p>
      </div>
      <div className="text-end">
        <p className="font-semibold tabular-nums">
          <bdi>{formatMoney(m.packPrice, format, 4)}</bdi>
        </p>
        {m.allowSplitPack && m.baseUnitPrice !== null && (
          <p className="text-sm text-muted tabular-nums">
            <bdi>{formatMoney(m.baseUnitPrice, format, 4)}</bdi> / <bdi>{localName({ nameEn: m.baseUnitNameEn, nameAr: m.baseUnitNameAr }, format.language)}</bdi>
          </p>
        )}
        <p className={`text-sm ${m.sellableQuantity <= 0 ? 'font-semibold text-danger' : ''}`}>{stockText(m)}</p>
        {m.nearestExpiry && (
          <p className="text-sm text-muted">
            {t('expiry')} <bdi dir="ltr">{showExpiry(m.nearestExpiry)}</bdi>
          </p>
        )}
      </div>
    </div>
  );
}

export function ClassBadges({ medicine: m }: { medicine: PosMedicine }) {
  const { t } = useTranslation('pos');
  if (m.isControlled) return <Badge tone="danger">{t('controlled')}</Badge>;
  return m.requiresPrescription ? <Badge tone="warning">{t('prescriptionOnly')}</Badge> : null;
}
