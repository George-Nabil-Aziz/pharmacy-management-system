import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { useCan, useSession } from '../../auth/session';
import { dayIn } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import type { Column } from '../../ui/DataTable';
import { CheckboxField, TextField } from '../../ui/Field';
import { Owed } from '../suppliers/Owed';
import type { SupplierAging } from './reports';
import { Amount, ReportTable } from './ReportTable';

type Row = SupplierAging & { id: string };

/** What the pharmacy owes each supplier on a day, and how late it is (US-05-21, US-09-13). */
export function SupplierAgingPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const ofOrganization = useCan('reports.organization.read');
  const me = useSession((s) => s.me!);
  const mayAll = ofOrganization && me.allBranches && me.branches.length > 1;
  const all = mayAll && get('all') === 'true';
  const columns = (totals: SupplierAging): Column<Row>[] => {
    const amount = (name: 'openingBalance' | 'notDue' | 'days1To30' | 'days31To60' | 'days61To90' | 'over90' | 'unappliedCredits' | 'overdue'): Column<Row> => ({
      header: t(`aging.${name}`), sort: name, numeric: true, cell: (r) => <Amount value={r[name]} />, total: <Amount value={totals[name]} />,
    });
    return [
      {
        header: t('aging.supplier'),
        sort: format.language === 'ar' ? 'supplierNameAr' : 'supplierNameEn',
        cell: (r) => (
          <Link to={`/suppliers/${r.supplier!.id}?branch=${all ? 'all' : branchId}`} className="text-accent underline">
            <bdi>{localName(r.supplier!, format.language)}</bdi>
          </Link>
        ),
      },
      { header: t('aging.balance'), sort: 'balance', numeric: true, cell: (r) => <Owed value={r.balance} />, total: <Owed value={totals.balance} /> },
      amount('overdue'),
      amount('notDue'),
      amount('days1To30'),
      amount('days31To60'),
      amount('days61To90'),
      amount('over90'),
      amount('openingBalance'),
      amount('unappliedCredits'),
    ];
  };
  return (
    <ReportTable<SupplierAging>
      branchId={branchId}
      path={all ? '/supplier-aging' : `/branches/${branchId}/supplier-aging`}
      ofBranch={!all}
      report="supplier-aging"
      title={t('aging.title')}
      help={t('aging.help')}
      ofPeriod={false}
      filters={['asOf']}
      rowId={(r) => r.supplier!.id}
      columns={columns}
    >
      <TextField label={t('aging.asOf')} type="date" max={dayIn(format.timeZone)} value={get('asOf') || dayIn(format.timeZone)} onChange={(e) => set({ asOf: e.target.value })} />
      {mayAll && <CheckboxField label={t('aging.allBranches')} checked={all} onChange={(e) => set({ all: e.target.checked ? 'true' : '' })} />}
    </ReportTable>
  );
}
