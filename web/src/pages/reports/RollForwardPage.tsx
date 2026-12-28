import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Amount, ReportTable } from './ReportTable';

/** `line` is Opening, Rounding, Closing or a type of movement. */
interface RollForwardLine {
  line: string;
  quantity: number | null;
  value: number;
}

const OWN = ['Opening', 'Rounding', 'Closing'];

/** How the value of the stock changed in a period (US-09-09). */
export function RollForwardPage() {
  const { t } = useTranslation(['reports', 'stock']);
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  return (
    <ReportTable<RollForwardLine, object>
      branchId={branchId}
      report="inventory/roll-forward"
      title={t('rollForward.title')}
      help={t('rollForward.help')}
      rowId={(r) => r.line}
      columns={() => [
        { header: t('rollForward.line'), cell: (r) => (OWN.includes(r.line) ? <strong>{t(`rollForward.lines.${r.line}`)}</strong> : t(`stock:types.${r.line}`)) },
        { header: t('rollForward.quantity'), numeric: true, cell: (r) => r.quantity !== null && <bdi>{formatNumber(r.quantity, format)}</bdi> },
        { header: t('stock.value'), numeric: true, cell: (r) => <Amount value={r.value} /> },
      ]}
    />
  );
}
