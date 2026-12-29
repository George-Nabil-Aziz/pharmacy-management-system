import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { MedicineName } from '../../ui/MedicineName';
import { Facts } from '../../ui/Section';
import { useReportColumns } from './columns';
import { FilterSelect } from './FilterSelect';
import { DISPOSITIONS, useMedicineLink, type MedicineRef } from './reports';
import { ReportTable } from './ReportTable';

interface ReturnRow {
  /** Missing in the totals, like the items. */
  return?: { id: string; number: string; businessDate: string; saleId: string; invoiceNumber: string; saleBusinessDate: string; reason: string; completedByName: string; approvedByName: string | null };
  items?: { medicine: MedicineRef; quantity: number; returnAmount: number; disposition: (typeof DISPOSITIONS)[number] }[];
  quantity: number;
  /** Without tax; the refunds contain it. */
  returnAmount: number;
  taxReversed: number;
  cashRefunded: number;
  cardRefunded: number;
  pendingInspection: number;
  restocked: number;
  discarded: number;
  /** Only in the totals. */
  returnRatePct: number | null;
}

/** What customers brought back, with the original sale and what became of the goods (US-09-06). */
export function ReturnsReportPage() {
  const { t } = useTranslation(['reports', 'returns']);
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const pathOf = useEntityPath();
  const medicine = useMedicineLink();
  const of = useReportColumns<ReturnRow & { id: string }>();
  const document = (type: string, id: string, number: string) => {
    const path = pathOf({ type, id }, branchId);
    const text = <bdi dir="ltr">{number}</bdi>;
    return path ? (
      <Link to={path} className="whitespace-nowrap text-accent underline">
        {text}
      </Link>
    ) : (
      text
    );
  };
  return (
    <ReportTable<ReturnRow>
      branchId={branchId}
      report="sales/returns"
      title={t('returnsReport.title')}
      help={t('returnsReport.help')}
      filters={['disposition']}
      rowId={(r) => r.return!.id}
      summary={(totals) => <Facts items={[{ label: t('returnsReport.rate'), value: of.formatPercent(totals.returnRatePct) }]} />}
      columns={(totals) => [
        { header: t('returnsReport.number'), sort: 'returnNumber', cell: (r) => document('SalesReturn', r.return!.id, r.return!.number) },
        { header: t('date'), sort: 'businessDate', cell: (r) => <bdi>{formatDate(r.return!.businessDate, format)}</bdi> },
        {
          header: t('returnsReport.sale'),
          sort: 'invoiceNumber',
          cell: (r) => (
            <>
              {document('Sale', r.return!.saleId, r.return!.invoiceNumber)}
              <bdi className="block text-sm text-muted">{formatDate(r.return!.saleBusinessDate, format)}</bdi>
            </>
          ),
        },
        {
          header: t('returnsReport.items'),
          cell: (r) => (
            <ul className="space-y-2">
              {r.items!.map((i, n) => (
                <li key={n}>
                  <MedicineName {...medicine(i.medicine)} /> <bdi>{`× ${formatNumber(i.quantity, format)}`}</bdi>
                  <span className="block text-sm text-muted">{t(`returns:dispositions.${i.disposition}`)}</span>
                </li>
              ))}
            </ul>
          ),
        },
        of.amount(t('returnsReport.amount'), 'returnAmount', (r) => r.returnAmount, totals.returnAmount),
        of.amount(t('returnsReport.tax'), 'taxReversed', (r) => r.taxReversed, totals.taxReversed),
        of.amount(t('sales.cashRefunded'), 'cashRefunded', (r) => r.cashRefunded, totals.cashRefunded),
        of.amount(t('sales.cardRefunded'), 'cardRefunded', (r) => r.cardRefunded, totals.cardRefunded),
        of.amount(t('returns:dispositions.PendingInspection'), 'pendingInspection', (r) => r.pendingInspection, totals.pendingInspection),
        of.amount(t('returns:dispositions.Restocked'), 'restocked', (r) => r.restocked, totals.restocked),
        of.amount(t('returns:dispositions.Discarded'), 'discarded', (r) => r.discarded, totals.discarded),
        { header: t('returnsReport.reason'), sort: 'reason', cell: (r) => <bdi>{r.return!.reason}</bdi> },
        { header: t('returnsReport.completedBy'), sort: 'completedByName', cell: (r) => <bdi>{r.return!.completedByName}</bdi> },
        { header: t('returnsReport.approvedBy'), sort: 'approvedByName', cell: (r) => <bdi>{r.return!.approvedByName ?? '—'}</bdi> },
      ]}
    >
      <FilterSelect name="disposition" label={t('returnsReport.disposition')} values={DISPOSITIONS} text={(d) => t(`returns:dispositions.${d}`)} />
    </ReportTable>
  );
}
