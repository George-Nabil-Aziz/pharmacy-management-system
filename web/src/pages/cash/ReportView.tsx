import { Fragment, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useSession } from '../../auth/session';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { CashReport } from './cash';
import { Variance } from './Variance';

/** The X or Z report as it is shown and printed. */
export function ReportView({ branchId, report, readAt }: { branchId: string; report: CashReport; /** When the figures were read. */ readAt: number }) {
  const { t } = useTranslation('cash');
  const format = useFormatSettings();
  const branch = useSession((s) => s.me!.branches.find((b) => b.id === branchId));
  const { session } = report;
  const { closing } = session;
  const { sales } = report;
  const card = sales.payments.find((p) => p.method === 'Card');
  const time = (value: string) => <bdi>{formatDateTime(value, format)}</bdi>;
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  return (
    <article aria-label={t(`reports.${report.type}`)} className="print-area max-w-xl space-y-4 rounded-md border border-line bg-surface p-6">
      <header className="text-center">
        <p className="font-semibold">
          <bdi>{branch?.name}</bdi>
        </p>
        <h2 className="text-lg font-semibold">{t(`reports.${report.type}`)}</h2>
        {report.type === 'X' && <p>{t('notFinal')}</p>}
      </header>
      <Lines>
        <Line label={t('cashier')}>
          <bdi>{session.userName}</bdi>
        </Line>
        <Line label={t('openedAt')}>{time(session.openedAt)}</Line>
        {closing && <Line label={t('closedAt')}>{time(closing.closedAt)}</Line>}
        {closing && (
          <Line label={t('closedBy')}>
            <bdi>{closing.closedByName}</bdi>
          </Line>
        )}
        {closing?.forceCloseReason && (
          <Line label={t('forceCloseReason')}>
            <bdi>{closing.forceCloseReason}</bdi>
          </Line>
        )}
      </Lines>
      <Lines>
        <Line label={t('openingFloat')}>{money(report.openingFloat)}</Line>
        <Line label={t('cashSales')}>{money(report.cashSales)}</Line>
        <Line label={t('cashIn')}>{money(report.cashIn)}</Line>
        <Line label={t('cashVoids')}>{money(report.cashVoids)}</Line>
        <Line label={t('cashRefunds')}>{money(report.cashRefunds)}</Line>
        <Line label={t('cashOut')}>{money(report.cashOut)}</Line>
        <Line label={t('expensePayouts')}>{money(report.expensePayouts)}</Line>
        {report.expensePayoutReversals > 0 && <Line label={t('expensePayoutReversals')}>{money(report.expensePayoutReversals)}</Line>}
        <Line label={t('expectedCash')} strong>
          {money(report.expectedCash)}
        </Line>
        {closing && (
          <>
            <Line label={t('countedCash')} strong>
              {money(closing.countedCash)}
            </Line>
            <Line label={t('variance')} strong>
              <Variance value={closing.variance} />
            </Line>
          </>
        )}
        {session.refusedCounts > 0 && <Line label={t('refusedCounts')}>{formatNumber(session.refusedCounts, format)}</Line>}
        {closing?.varianceNote && (
          <Line label={t('varianceNote')}>
            <bdi>{closing.varianceNote}</bdi>
          </Line>
        )}
      </Lines>
      <Lines title={t('sales')}>
        <Line label={t('saleCount')}>{formatNumber(sales.saleCount, format)}</Line>
        <Line label={t('grossSales')}>{money(sales.grossAmount)}</Line>
        <Line label={t('discounts')}>{money(sales.discountAmount)}</Line>
        <Line label={t('salesTotal')}>{money(sales.totalAmount)}</Line>
        <Line label={t('voidCount')}>{formatNumber(sales.voidCount, format)}</Line>
        <Line label={t('voidTotal')}>{money(sales.voidAmount)}</Line>
        <Line label={t('returnCount')}>{formatNumber(sales.returnCount, format)}</Line>
        <Line label={t('returnTotal')}>{money(sales.returnTotalAmount)}</Line>
        <Line label={t('netSales')} strong>
          {money(sales.netSalesAmount)}
        </Line>
      </Lines>
      {sales.taxes.length > 0 && (
        <Lines title={t('taxByRate')}>
          {sales.taxes.map((tax) => (
            <Fragment key={tax.ratePercent}>
              <Line label={t('taxOfSales', { rate: formatNumber(tax.ratePercent, format) })}>{money(tax.taxAmount)}</Line>
              {tax.returnedNetAmount > 0 && <Line label={t('taxOfReturns', { rate: formatNumber(tax.ratePercent, format) })}>{money(tax.returnedTaxAmount)}</Line>}
            </Fragment>
          ))}
        </Lines>
      )}
      <Lines title={t('card')}>
        <Line label={t('cardReceived')}>{money(card?.received ?? 0)}</Line>
        <Line label={t('cardVoided')}>{money(card?.voided ?? 0)}</Line>
        <Line label={t('cardRefunded')}>{money(card?.refunded ?? 0)}</Line>
      </Lines>
      {closing?.denominations && closing.denominations.length > 0 && (
        <Lines title={t('denominations')}>
          {closing.denominations.map((d) => (
            <Line key={d.denomination} label={<bdi>{formatMoney(d.denomination, format)}</bdi>}>
              <bdi dir="ltr">{`× ${formatNumber(d.count, format)}`}</bdi>
            </Line>
          ))}
        </Lines>
      )}
      <p className="text-sm text-muted">{t('asOf', { time: formatDateTime(new Date(readAt).toISOString(), format) })}</p>
    </article>
  );
}

function Lines({ title, children }: { title?: string; children: ReactNode }) {
  return (
    <section className="border-t border-line pt-3">
      {title && <h3 className="mb-1 font-semibold">{title}</h3>}
      <dl className="space-y-1">{children}</dl>
    </section>
  );
}

function Line({ label, strong = false, children }: { label: ReactNode; strong?: boolean; children: ReactNode }) {
  return (
    <div className={`flex justify-between gap-4 ${strong ? 'font-semibold' : ''}`}>
      <dt>{label}</dt>
      <dd className="text-end tabular-nums">{children}</dd>
    </div>
  );
}
