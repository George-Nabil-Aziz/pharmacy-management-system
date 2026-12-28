import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { formatDate } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Facts } from '../../ui/Section';
import { useReportColumns } from './columns';
import { FilterSelect } from './FilterSelect';
import { LOSS_TYPES, type MedicineRef } from './reports';
import { Amount, ReportTable } from './ReportTable';

interface LossRow {
  type: (typeof LOSS_TYPES)[number];
  medicine?: MedicineRef;
  loss?: { businessDate: string; batchNumber: string; unitCost: number; documentType: string; documentId: string; documentNumber: string | null };
  /** Negative when a stocktake found more than expected. */
  quantity: number;
  costValue: number;
}

interface LossTotals {
  quantity: number;
  costValue: number;
  types: LossRow[];
}

/** Goods that were lost and what they had cost (US-09-11). */
export function LossesPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const pathOf = useEntityPath();
  const of = useReportColumns<LossRow & { id: string }>();
  return (
    <ReportTable<LossRow, LossTotals>
      branchId={branchId}
      report="inventory/losses"
      title={t('losses.title')}
      help={t('losses.help')}
      filters={['type']}
      rowId={(r, i) => `${r.loss!.documentId}/${i}`}
      summary={(totals) => <Facts items={totals.types.map((x) => ({ label: t(`losses.types.${x.type}`), value: <Amount value={x.costValue} /> }))} />}
      columns={(totals) => [
        { header: t('date'), sort: 'businessDate', cell: (r) => <bdi>{formatDate(r.loss!.businessDate, format)}</bdi> },
        { header: t('losses.type'), sort: 'type', cell: (r) => t(`losses.types.${r.type}`) },
        of.medicine,
        { header: t('stock.batch'), sort: 'batchNumber', cell: (r) => <bdi dir="ltr">{r.loss!.batchNumber}</bdi> },
        {
          header: t('losses.document'),
          sort: 'documentNumber',
          cell: (r) => {
            const path = pathOf({ type: r.loss!.documentType, id: r.loss!.documentId }, branchId);
            const number = <bdi dir="ltr">{r.loss!.documentNumber ?? '—'}</bdi>;
            return path && r.loss!.documentNumber ? (
              <Link to={path} className="whitespace-nowrap text-accent underline">
                {number}
              </Link>
            ) : (
              number
            );
          },
        },
        of.count(t('losses.quantity'), 'quantity', (r) => r.quantity, totals.quantity),
        { header: t('stock.unitCost'), sort: 'unitCost', numeric: true, cell: (r) => <Amount value={r.loss!.unitCost} decimals={4} /> },
        of.amount(t('expiry.costValue'), 'costValue', (r) => r.costValue, totals.costValue),
      ]}
    >
      <FilterSelect name="type" label={t('losses.type')} values={LOSS_TYPES} text={(x) => t(`losses.types.${x}`)} />
    </ReportTable>
  );
}
