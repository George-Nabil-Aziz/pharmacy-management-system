import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { localName } from '../../lib/localName';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import type { Column } from '../../ui/DataTable';
import { useReportColumns } from './columns';
import { GroupBy } from './GroupBy';
import type { CategoryRef, MedicineRef, SupplierAging } from './reports';
import { ReportTable } from './ReportTable';

interface PurchaseRow {
  supplier?: NonNullable<SupplierAging['supplier']>;
  medicine?: MedicineRef;
  category?: CategoryRef;
  businessDate?: string;
  /** Units, with free ones. */
  receivedQuantity: number;
  receipts: number;
  reversals: number;
  supplierReturns: number;
  netPurchases: number;
}

/** Goods received and sent back, at their cost (US-09-12). */
export function PurchasesReportPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const { language } = useFormatSettings();
  const { get } = useUrlFilters();
  const pathOf = useEntityPath();
  const of = useReportColumns<PurchaseRow & { id: string }>();
  const supplier: Column<PurchaseRow & { id: string }> = {
    header: t('groups.supplier'),
    sort: language === 'ar' ? 'supplierNameAr' : 'supplierNameEn',
    cell: (r) => {
      const path = r.supplier && pathOf({ type: 'Supplier', id: r.supplier.id });
      const name = r.supplier && <bdi>{localName(r.supplier, language)}</bdi>;
      return path ? (
        <Link to={path} className="text-accent underline">
          {name}
        </Link>
      ) : (
        name
      );
    },
  };
  const group = { medicine: of.medicine, category: of.category, day: of.day }[get('groupBy')] ?? supplier;
  return (
    <ReportTable<PurchaseRow>
      branchId={branchId}
      report="purchases"
      title={t('purchases.title')}
      help={t('purchases.help')}
      filters={['groupBy']}
      rowId={(r) => r.supplier?.id ?? r.medicine?.id ?? r.category?.id ?? r.businessDate!}
      columns={(totals) => [
        group,
        of.count(t('purchases.receivedQuantity'), 'receivedQuantity', (r) => r.receivedQuantity, totals.receivedQuantity),
        of.amount(t('purchases.receipts'), 'receipts', (r) => r.receipts, totals.receipts),
        of.amount(t('purchases.reversals'), 'reversals', (r) => r.reversals, totals.reversals),
        of.amount(t('purchases.supplierReturns'), 'supplierReturns', (r) => r.supplierReturns, totals.supplierReturns),
        of.amount(t('purchases.netPurchases'), 'netPurchases', (r) => r.netPurchases, totals.netPurchases),
      ]}
    >
      <GroupBy options={['supplier', 'medicine', 'category', 'day']} />
    </ReportTable>
  );
}
