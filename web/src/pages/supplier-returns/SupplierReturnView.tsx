import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { printPage } from '../../lib/print';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { Facts } from '../../ui/Section';
import { showExpiry } from '../receipts/receipts';
import { useUserNames } from '../users/users';
import { PostReturnDialog } from './PostReturnDialog';
import type { ReturnLine, SupplierReturn } from './supplierReturns';
import { SupplierReturnStatus } from './SupplierReturnStatus';

interface Props {
  branchId: string;
  record: Versioned<SupplierReturn>;
  /** Posted a moment ago on this page. */
  posted: boolean;
  onPosted: (record: Versioned<SupplierReturn>) => void;
  onReload: () => unknown;
}

/** A return that is not edited here, with its batches; also the paper that the supplier's representative signs. */
export function SupplierReturnView({ branchId, record, posted, onPosted, onReload }: Props) {
  const { t } = useTranslation('supplierReturns');
  const format = useFormatSettings();
  const canPost = useCan('procurement.supplier-returns.post');
  const branch = useSession((s) => s.me!.branches.find((b) => b.id === branchId));
  const r = record.data;
  const supplierPath = useEntityPath()({ type: 'Supplier', id: r.supplier.id });
  const userName = useUserNames();
  const [posting, setPosting] = useState(false);
  const title = r.number ?? t('draftOf', { date: formatDate(r.createdAt, format) });
  const supplier = <bdi>{localName(r.supplier, format.language)}</bdi>;
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={title} description={<SupplierReturnStatus status={r.status} />}>
          <Button variant="secondary" onClick={() => printPage('A4')}>
            {t('print')}
          </Button>
          {canPost && r.status === 'Draft' && !r.needsAnotherPerson && <Button onClick={() => setPosting(true)}>{t('post.open')}</Button>}
        </PageHeader>
        <div className="mb-4 empty:hidden">
          {posted && r.status === 'Posted' && <Alert>{t('messages.posted')}</Alert>}
          {canPost && r.needsAnotherPerson && <Alert tone="warning">{t('secondPerson.required')}</Alert>}
        </div>
      </div>
      <article aria-label={title} className="print-area space-y-4">
        <header className="hidden print:block">
          <p className="font-semibold">
            <bdi>{branch?.name}</bdi>
          </p>
          <h2 className="text-lg font-semibold">
            {t('document')} <bdi dir="ltr">{r.number}</bdi> {r.status !== 'Posted' && <>({t(`statuses.${r.status}`)})</>}
          </h2>
        </header>
        <Facts
          items={[
            {
              label: t('supplier'),
              value: supplierPath ? (
                <Link to={supplierPath} className="text-accent underline print:text-inherit print:no-underline">
                  {supplier}
                </Link>
              ) : (
                supplier
              ),
            },
            { label: t('reason'), value: t(`reasons.${r.reasonCode}`) },
            ...(r.postedAt
              ? [
                  {
                    label: t('postedAt'),
                    value: (
                      <>
                        <bdi>{formatDateTime(r.postedAt, format)}</bdi>{' '}
                        {r.postedBy && userName && (
                          <span className="block">
                            <bdi>{userName(r.postedBy)}</bdi>
                          </span>
                        )}
                      </>
                    ),
                  },
                ]
              : []),
            { label: t('total'), value: <bdi className="font-semibold">{formatMoney(r.totalValue, format)}</bdi> },
            ...(r.notes ? [{ label: t('notes'), value: <bdi className="whitespace-pre-line">{r.notes}</bdi> }] : []),
          ]}
        />
        <Lines lines={r.lines} total={r.totalValue} />
        <p className="text-sm text-muted">{t('valueHelp')}</p>
        <div className="print-only">
          <div className="mt-10 grid grid-cols-2 gap-12">
            {['handedOver', 'received'].map((who) => (
              <div key={who} className="space-y-8">
                <p className="font-semibold">{t(`sign.${who}`)}</p>
                {['name', 'signature', 'date'].map((what) => (
                  <p key={what} className="flex items-end gap-2">
                    <span>{t(`sign.${what}`)}</span>
                    <span className="grow border-b border-line" />
                  </p>
                ))}
              </div>
            ))}
          </div>
        </div>
      </article>
      {posting && <PostReturnDialog branchId={branchId} record={record} onPosted={onPosted} onReload={onReload} onClose={() => setPosting(false)} />}
    </>
  );
}

function Lines({ lines, total }: { lines: ReturnLine[]; total: number }) {
  const { t } = useTranslation('supplierReturns');
  const format = useFormatSettings();
  return (
    <DataTable
      caption={t('lines')}
      rows={lines}
      empty={t('noLines')}
      totalLabel={t('total')}
      columns={[
        {
          header: t('medicine'),
          cell: (l) => (
            <>
              <MedicineName medicine={l.medicine} />
              <bdi dir="ltr" className="text-sm">
                {l.medicine.strengthText}
              </bdi>{' '}
              {l.medicine.isControlled && <Badge tone="warning">{t('controlled')}</Badge>}
            </>
          ),
        },
        {
          header: t('batch'),
          cell: (l) => (
            <>
              <bdi dir="ltr">{l.batchNumber}</bdi>
              {l.selectionMode === 'Manual' && <span className="block text-sm text-muted print:hidden">{t('chosen')}</span>}
            </>
          ),
        },
        { header: t('expiry'), cell: (l) => <bdi dir="ltr">{showExpiry(l.expiryDate)}</bdi> },
        { header: t('units'), numeric: true, cell: (l) => formatNumber(l.quantity, format) },
        { header: t('packSize'), numeric: true, cell: (l) => formatNumber(l.medicine.packSize, format) },
        { header: t('unitCost'), numeric: true, cell: (l) => <bdi>{formatMoney(l.unitCost, format, 4)}</bdi> },
        { header: t('value'), numeric: true, cell: (l) => <bdi>{formatMoney(l.lineValue, format)}</bdi>, total: <bdi>{formatMoney(total, format)}</bdi> },
      ]}
    />
  );
}
