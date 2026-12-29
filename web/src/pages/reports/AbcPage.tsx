import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Facts } from '../../ui/Section';
import { Bars } from './Bars';
import { useReportColumns } from './columns';
import type { MedicineRef } from './reports';
import { Amount, ReportTable } from './ReportTable';

interface Ranked {
  rank: number;
  medicine: MedicineRef;
  quantityPacks: number;
  netSales: number;
  /** Null without positive net sales. */
  share: number | null;
  cumulativeShare: number | null;
  class: 'A' | 'B' | 'C';
}

interface Totals {
  netSales: number;
  share: number | null;
  classes: { class: Ranked['class']; medicineCount: number; netSales: number; share: number | null }[];
}

const TONES = { A: 'good', B: 'warning', C: 'neutral' } as const;

/** The few medicines that bring most of the sales, and the many that bring little (US-09-22). */
export function AbcPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const of = useReportColumns<Ranked & { id: string }>();
  return (
    <ReportTable<Ranked, Totals>
      branchId={branchId}
      report="analytics/abc"
      title={t('abc.title')}
      help={t('abc.help')}
      rowId={(r) => r.medicine.id}
      summary={(totals) => (
        <Facts
          items={totals.classes.map((c) => ({
            label: t(`abc.classes.${c.class}`),
            value: (
              <>
                {t('abc.medicines', { number: formatNumber(c.medicineCount, format) })}
                <span className="block">
                  <Amount value={c.netSales} /> ({of.formatPercent(c.share)})
                </span>
              </>
            ),
          }))}
        />
      )}
      columns={(totals) => [
        of.count(t('abc.rank'), 'rank', (r) => r.rank),
        of.medicine,
        { header: t('abc.class'), sort: 'class', cell: (r) => <Badge tone={TONES[r.class]}>{r.class}</Badge> },
        of.amount(t('sales.netSales'), 'netSales', (r) => r.netSales, totals.netSales),
        of.percent(t('share'), 'share', (r) => r.share, totals.share),
        { header: t('abc.cumulative'), sort: 'cumulativeShare', numeric: true, cell: (r) => of.formatPercent(r.cumulativeShare) },
        { header: t('abc.bar'), cell: (r) => <Bars values={[r.share ?? 0]} max={100} /> },
        { header: t('analysis.packs'), sort: 'quantityPacks', numeric: true, cell: (r) => <bdi>{formatNumber(r.quantityPacks, format)}</bdi> },
      ]}
    />
  );
}
