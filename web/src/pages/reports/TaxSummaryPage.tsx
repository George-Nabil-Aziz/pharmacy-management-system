import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { Alert } from '../../ui/Alert';
import { Facts } from '../../ui/Section';
import { useReportColumns } from './columns';
import { Amount, ReportTable } from './ReportTable';

interface TaxFigures {
  netSales: number;
  returnedNet: number;
  taxableBase: number;
  taxOnSales: number;
  taxReversed: number;
  netTaxCollected: number;
}

interface TaxRow extends TaxFigures {
  taxCategoryCode: string;
  ratePercent: number;
}

interface TaxTotals extends TaxFigures {
  /** Tax on supplier invoices for each rate, for information. */
  inputTax: { ratePercent: number; net: number; tax: number }[];
  inputTaxTotal: number;
}

/** Tax of the sales for each rate (US-09-17). */
export function TaxSummaryPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const of = useReportColumns<TaxRow & { id: string }>();
  return (
    <ReportTable<TaxRow, TaxTotals>
      branchId={branchId}
      report="tax-summary"
      title={t('tax.title')}
      help={t('tax.help')}
      rowId={(r) => `${r.taxCategoryCode}/${r.ratePercent}`}
      summary={(totals) => (
        <div className="space-y-4">
          <Alert tone="warning">{t('tax.notAReturn')}</Alert>
          <Facts
            items={[
              { label: t('tax.netTaxCollected'), value: <Amount value={totals.netTaxCollected} /> },
              { label: t('tax.inputTax'), value: <Amount value={totals.inputTaxTotal} /> },
              ...totals.inputTax.map((i) => ({ label: t('tax.inputTaxOf', { rate: i.ratePercent }), value: <Amount value={i.tax} /> })),
            ]}
          />
        </div>
      )}
      columns={(totals) => [
        { header: t('tax.category'), sort: 'taxCategoryCode', cell: (r) => <bdi>{r.taxCategoryCode}</bdi> },
        { header: t('tax.rate'), sort: 'ratePercent', numeric: true, cell: (r) => of.formatPercent(r.ratePercent) },
        of.amount(t('tax.netSales'), 'netSales', (r) => r.netSales, totals.netSales),
        of.amount(t('tax.returnedNet'), 'returnedNet', (r) => r.returnedNet, totals.returnedNet),
        of.amount(t('tax.taxableBase'), 'taxableBase', (r) => r.taxableBase, totals.taxableBase),
        of.amount(t('tax.taxOnSales'), 'taxOnSales', (r) => r.taxOnSales, totals.taxOnSales),
        of.amount(t('tax.taxReversed'), 'taxReversed', (r) => r.taxReversed, totals.taxReversed),
        of.amount(t('tax.netTaxCollected'), 'netTaxCollected', (r) => r.netTaxCollected, totals.netTaxCollected),
      ]}
    />
  );
}
