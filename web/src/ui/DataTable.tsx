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
}

interface Props<T extends { id: string }> {
  /** Name of the table for screen readers. */
  caption: string;
  columns: Column<T>[];
  rows: T[];
  /** Shown instead of the table when there are no rows. */
  empty: string;
}

export function DataTable<T extends { id: string }>({ caption, columns, rows, empty }: Props<T>) {
  if (rows.length === 0) return <p className="rounded-md border border-line bg-surface p-6 text-center text-muted">{empty}</p>;
  return (
    <div className="overflow-x-auto rounded-md border border-line bg-surface">
      <table className="w-full border-collapse">
        <caption className="sr-only">{caption}</caption>
        <thead>
          <tr className="border-b border-line">
            {columns.map((c) => (
              <th key={c.header} scope="col" className={`px-4 py-3 font-semibold whitespace-nowrap ${c.numeric ? 'text-end' : 'text-start'}`}>
                {c.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id} className="border-b border-line last:border-b-0">
              {columns.map((c) => (
                <td key={c.header} className={`px-4 py-3 align-top ${c.numeric ? 'text-end tabular-nums' : 'text-start'}`}>
                  {c.cell(row)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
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
