import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan, useSeveralBranches } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { CheckboxField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { reportsPage } from '../reports/reports';
import type { DashboardData } from './tiles';
import { SalesTrend } from './SalesTrend';

/** The pharmacy today (US-09-20). Every tile leads to its report. */
export function Dashboard({ branchId }: { branchId: string }) {
  const { t } = useTranslation('dashboard');
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const several = useSeveralBranches();
  const all = several && get('all') === 'true';
  const seesCashReport = useCan('reports.finance.read');
  const path = all ? '/dashboard' : `/branches/${branchId}/dashboard`;
  const query = useQuery({ queryKey: [['branch', branchId], 'dashboard', path], queryFn: () => apiFetch<DashboardData>(path), staleTime: 0, refetchInterval: 60_000 });
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  const count = (value: number) => formatNumber(value, format);
  return (
    <QueryView query={query}>
      {(d) => (
        <div className="space-y-6">
          <div className="flex flex-wrap items-center gap-x-6 gap-y-2">
            <h2 className="text-lg font-semibold">
              {t('today')} <bdi>{formatDate(d.businessDate, format)}</bdi>
            </h2>
            {several && <CheckboxField label={t('allBranches')} checked={all} onChange={(e) => set({ all: e.target.checked ? 'true' : '' })} />}
          </div>
          <ul className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
            {d.sales && (
              <Tile label={t('netSales')} value={money(d.sales.netSales)} to={`${reportsPage(branchId)}/sales?preset=Today`}>
                {t('saleCount', { number: count(d.sales.saleCount) })}
                {d.sales.averageBasket !== null && <span className="block">{t('averageBasket', { amount: formatMoney(d.sales.averageBasket, format) })}</span>}
              </Tile>
            )}
            {d.profit && (
              <Tile label={t('grossProfit')} value={money(d.profit.grossProfit)} to={`${reportsPage(branchId)}/profit?preset=Today`}>
                {d.profit.grossMarginPct !== null && t('margin', { percent: count(d.profit.grossMarginPct) })}
              </Tile>
            )}
            {d.openCash && (
              <Tile label={t('openCash')} value={money(d.openCash.cash)} to={seesCashReport ? `${reportsPage(branchId)}/cash-sessions` : undefined}>
                {t('sessionCount', { number: count(d.openCash.sessionCount) })}
                {d.openCash.withoutOwn && <span className="block">{t('withoutOwn')}</span>}
              </Tile>
            )}
            {d.lowStock && <Tile label={t('lowStock')} value={count(d.lowStock.medicineCount)} to={`/b/${branchId}/stock/low-stock`} />}
            {d.expiry && <Tile label={t('nearExpiry')} value={money(d.expiry.nearExpiry)} to={`${reportsPage(branchId)}/expiry`} />}
            {d.expiry && <Tile label={t('expired')} value={money(d.expiry.expired)} to={`${reportsPage(branchId)}/expiry`} warning={d.expiry.expired > 0} />}
          </ul>
          {d.sales && <SalesTrend days={d.sales.trend} />}
          <p className="text-sm text-muted">{t('asOf', { time: formatDateTime(d.dataAsOf, format) })}</p>
        </div>
      )}
    </QueryView>
  );
}

function Tile({ label, value, to, warning = false, children }: { label: string; value: ReactNode; to?: string; warning?: boolean; children?: ReactNode }) {
  return (
    <li className="rounded-md border border-line bg-surface p-4">
      <p className="text-sm">
        {to ? (
          <Link to={to} className="text-accent underline">
            {label}
          </Link>
        ) : (
          label
        )}
      </p>
      <p className={`mt-1 text-2xl font-semibold ${warning ? 'text-danger' : ''}`}>{value}</p>
      {children && <p className="mt-1 text-sm text-muted">{children}</p>}
    </li>
  );
}
