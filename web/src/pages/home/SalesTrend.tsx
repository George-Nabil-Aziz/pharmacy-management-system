import { useTranslation } from 'react-i18next';
import { formatDate, formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable } from '../../ui/DataTable';

const [WIDTH, HEIGHT, GAP] = [560, 120, 6];

/** Net sales of the last days as bars, and the same numbers as a table. The newest day is at the end of the line of reading. */
export function SalesTrend({ days }: { days: { businessDate: string; netSales: number }[] }) {
  const { t } = useTranslation('dashboard');
  const format = useFormatSettings();
  const [top, bottom] = [Math.max(0, ...days.map((d) => d.netSales)), Math.min(0, ...days.map((d) => d.netSales))];
  const scale = HEIGHT / (top - bottom || 1);
  const zero = top * scale;
  const step = WIDTH / days.length;
  const best = days.reduce((a, b) => (b.netSales > a.netSales ? b : a));
  const text = (d: { businessDate: string; netSales: number }) => `${formatDate(d.businessDate, format)}: ${formatMoney(d.netSales, format)}`;
  return (
    <figure className="rounded-md border border-line bg-surface p-4">
      <figcaption className="mb-3 font-semibold">{t('trend.title', { days: days.length })}</figcaption>
      <svg viewBox={`0 0 ${WIDTH} ${HEIGHT + 1}`} role="img" aria-label={t('trend.summary', { best: text(best), last: text(days.at(-1)!) })} className="h-auto w-full max-w-3xl">
        <line x1={0} x2={WIDTH} y1={zero + 0.5} y2={zero + 0.5} className="stroke-line" />
        {days.map((d, i) => {
          const height = Math.abs(d.netSales) * scale;
          const x = (format.language === 'ar' ? days.length - 1 - i : i) * step;
          return (
            <g key={d.businessDate} className="group">
              {/* The whole column answers to the mouse, not only a low bar. */}
              <rect x={x} y={0} width={step} height={HEIGHT} fill="transparent" />
              <rect x={x + GAP / 2} y={d.netSales < 0 ? zero : zero - height} width={step - GAP} height={height} rx={Math.min(4, height / 2)} className="fill-accent group-hover:fill-accent-strong" />
              <title>{text(d)}</title>
            </g>
          );
        })}
      </svg>
      <p className="mt-2 flex max-w-3xl justify-between text-sm text-muted">
        <bdi>{formatDate(days[0].businessDate, format)}</bdi>
        <bdi>{formatDate(days.at(-1)!.businessDate, format)}</bdi>
      </p>
      <details className="mt-2">
        <summary className="cursor-pointer text-accent">{t('trend.asTable')}</summary>
        <div className="mt-2 max-w-md">
          <DataTable
            caption={t('trend.title', { days: days.length })}
            rows={days.map((d) => ({ ...d, id: d.businessDate }))}
            empty=""
            columns={[
              { header: t('trend.date'), cell: (d) => <bdi>{formatDate(d.businessDate, format)}</bdi> },
              { header: t('netSales'), numeric: true, cell: (d) => <bdi>{formatMoney(d.netSales, format)}</bdi> },
            ]}
          />
        </div>
      </details>
    </figure>
  );
}
