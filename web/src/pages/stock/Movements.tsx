import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable } from '../../ui/DataTable';
import { useUserNames } from '../users/users';
import { stockPage, type Movement } from './stock';

interface Props {
  branchId: string;
  caption: string;
  empty: string;
  rows: Movement[];
  /** False where all movements are of one batch. */
  withBatch?: boolean;
}

/** Rows of the stock ledger with the documents they come from (US-04-08-AC1). */
export function Movements({ branchId, caption, empty, rows, withBatch = true }: Props) {
  const { t } = useTranslation('stock');
  const format = useFormatSettings();
  const pathOf = useEntityPath();
  const userName = useUserNames();
  const canSeeBatches = useCan('inventory.batches.read');
  const batch = (m: Movement) => {
    const number = <bdi dir="ltr">{m.batchNumber}</bdi>;
    return canSeeBatches ? (
      <Link to={`${stockPage(branchId)}/batches/${m.batchId}`} className="text-accent underline">
        {number}
      </Link>
    ) : (
      number
    );
  };
  const source = (m: Movement) => {
    const path = pathOf({ type: m.sourceDocumentType, id: m.sourceDocumentId }, branchId);
    const name = m.sourceDocumentNumber ? <bdi dir="ltr" className="whitespace-nowrap">{m.sourceDocumentNumber}</bdi> : t(`documents.${m.sourceDocumentType}`);
    return path ? (
      <Link to={path} className="text-accent underline">
        {name}
      </Link>
    ) : (
      name
    );
  };
  return (
    <DataTable
      caption={caption}
      empty={empty}
      rows={rows}
      columns={[
        { header: t('card.businessDate'), cell: (m) => <bdi>{formatDate(m.businessDate, format)}</bdi> },
        { header: t('card.occurredAt'), cell: (m) => <bdi>{formatDateTime(m.occurredAt, format)}</bdi> },
        ...(withBatch ? [{ header: t('batch'), cell: batch }] : []),
        { header: t('card.type'), cell: (m) => t(`types.${m.type}`) },
        { header: t('card.quantity'), numeric: true, cell: (m) => <bdi dir="ltr">{`${m.quantityDelta > 0 ? '+' : ''}${formatNumber(m.quantityDelta, format)}`}</bdi> },
        { header: t('card.balance'), numeric: true, cell: (m) => formatNumber(m.balanceAfter, format) },
        { header: t('card.document'), cell: source },
        ...(userName ? [{ header: t('card.user'), cell: (m: Movement) => <bdi>{userName(m.userId)}</bdi> }] : []),
        ...(rows.some((m) => m.unitCost !== undefined) ? [{ header: t('unitCost'), numeric: true, cell: (m: Movement) => m.unitCost !== undefined && <bdi>{formatMoney(m.unitCost, format, 4)}</bdi> }] : []),
      ]}
    />
  );
}
