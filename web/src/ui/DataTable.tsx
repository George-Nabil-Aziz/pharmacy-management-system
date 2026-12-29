import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { formatNumber } from '../lib/format';
import { useFormatSettings } from '../lib/useFormatSettings';
import { Button } from './Button';

export interface Column<T> {
  header: string;
  cell: (row: T) => ReactNode;
  /** Numbers are aligned to the end of the column. */
  numeric?: boolean;
  /** Name the server sorts this column by; its header becomes a button. */
  sort?: string;
  /** Shown below the rows. The first column holds the label of the totals instead. */
  total?: ReactNode;
}

interface Props<T extends { id: string }> {
  /** Name of the table for screen readers. */
  caption: string;
  columns: Column<T>[];
  rows: T[];
  /** Shown instead of the table when there are no rows. */
  empty: string;
  /** Label of the row with the totals; needed when a column has one. */
  totalLabel?: string;
  /** The present order: the name of a column, with `-` for descending. */
  sort?: string;
  onSort?: (sort: string) => void;
}

/** A table wider than the screen is a stop for the Tab key, because without a link in it the arrow keys could not reach its other columns. */
function scrollWithKeyboard(box: HTMLDivElement | null): (() => void) | undefined {
  if (!box || typeof ResizeObserver === 'undefined') return;
  const observer = new ResizeObserver(() => {
    if (box.scrollWidth > box.clientWidth) box.tabIndex = 0;
    else box.removeAttribute('tabindex');
  });
  observer.observe(box);
  observer.observe(box.firstElementChild!);
  return () => observer.disconnect();
}

export function DataTable<T extends { id: string }>({ caption, columns, rows, empty, totalLabel, sort = '', onSort }: Props<T>) {
  if (rows.length === 0) return <p className="rounded-md border border-line bg-surface p-6 text-center text-muted">{empty}</p>;
  // The first column names the row. With many columns it would be squeezed to one word a line; the table scrolls instead.
  const wide = columns.length > 5;
  return (
    <div ref={scrollWithKeyboard} className="overflow-x-auto rounded-md border border-line bg-surface">
      <table className="w-full border-collapse">
        <caption className="sr-only">{caption}</caption>
        <thead>
          <tr className="border-b border-line">
            {columns.map((c) => {
              const direction = c.sort && sort === c.sort ? 'ascending' : c.sort && sort === `-${c.sort}` ? 'descending' : undefined;
              // The largest amounts and the first names are what one looks for, so the first click shows them.
              const next = direction === 'descending' || (!direction && !c.numeric) ? c.sort : `-${c.sort}`;
              return (
                <th key={c.header} scope="col" aria-sort={direction} className={`px-4 py-3 font-semibold whitespace-nowrap ${c.numeric ? 'text-end' : 'text-start'}`}>
                  {c.sort && onSort ? (
                    <button type="button" className="font-semibold hover:underline" onClick={() => onSort(next!)}>
                      {c.header}
                      {direction && <span aria-hidden="true">{direction === 'ascending' ? ' ▲' : ' ▼'}</span>}
                    </button>
                  ) : (
                    c.header
                  )}
                </th>
              );
            })}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id} className="border-b border-line last:border-b-0">
              {columns.map((c, i) => (
                <td key={c.header} className={`px-4 py-3 align-top ${wide && i === 0 ? 'min-w-44 ' : ''}${c.numeric ? 'text-end tabular-nums' : 'text-start'}`}>
                  {c.cell(row)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
        {columns.some((c) => c.total !== undefined) && (
          <tfoot>
            <tr className="border-t-2 border-line font-semibold">
              <th scope="row" className="px-4 py-3 text-start">
                {totalLabel}
              </th>
              {columns.slice(1).map((c) => (
                <td key={c.header} className={`px-4 py-3 ${c.numeric ? 'text-end tabular-nums' : 'text-start'}`}>
                  {c.total}
                </td>
              ))}
            </tr>
          </tfoot>
        )}
      </table>
    </div>
  );
}

/** Response of the lists that are read page by page. */
export interface Page<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export function Pagination({ page, onPage }: { page: Page<unknown>; onPage: (page: number) => void }) {
  const { t } = useTranslation();
  const format = useFormatSettings();
  const pages = Math.max(1, Math.ceil(page.totalCount / page.pageSize));
  if (pages === 1 && page.page === 1) return null;
  const number = (value: number) => formatNumber(value, format);
  return (
    <nav aria-label={t('pages')} className="mt-4 flex flex-wrap items-center gap-3">
      <Button variant="secondary" disabled={page.page <= 1} onClick={() => onPage(page.page - 1)}>
        {t('previous')}
      </Button>
      <p aria-live="polite">{t('pageOf', { page: number(page.page), pages: number(pages), total: number(page.totalCount) })}</p>
      <Button variant="secondary" disabled={page.page >= pages} onClick={() => onPage(page.page + 1)}>
        {t('next')}
      </Button>
    </nav>
  );
}
