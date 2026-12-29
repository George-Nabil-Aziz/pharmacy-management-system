import { useTranslation } from 'react-i18next';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable } from '../../ui/DataTable';
import { Section } from '../../ui/Section';
import type { StatusChange } from './prescriptions';
import { PrescriptionStatus } from './PrescriptionStatus';

/** Reasons the server writes itself, as it writes them. */
const SYSTEM_REASONS: Record<string, string> = { 'Edited after verification': 'edited', 'Validity ended': 'expired' };

/** The status changes, oldest first (US-08-09-AC3). */
export function History({ changes }: { changes: StatusChange[] }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const reasonText = (reason: string) => {
    const refill = /^Refill (\d+)$/.exec(reason);
    return refill ? t('history.reasons.refill', { number: formatNumber(Number(refill[1]), format) }) : reason in SYSTEM_REASONS ? t(`history.reasons.${SYSTEM_REASONS[reason]}`) : reason;
  };
  return (
    <Section title={t('history.title')}>
      <DataTable
        caption={t('history.title')}
        rows={changes.map((c, i) => ({ ...c, id: String(i) }))}
        empty={t('history.empty')}
        columns={[
          { header: t('history.date'), cell: (c) => <bdi>{formatDateTime(c.changedAt, format)}</bdi> },
          { header: t('history.from'), cell: (c) => c.fromStatus && <PrescriptionStatus status={c.fromStatus} /> },
          { header: t('history.to'), cell: (c) => <PrescriptionStatus status={c.toStatus} /> },
          { header: t('history.by'), cell: (c) => <bdi>{c.changedByName ?? t('history.system')}</bdi> },
          { header: t('common:reason'), cell: (c) => c.reason && <bdi>{reasonText(c.reason)}</bdi> },
        ]}
      />
    </Section>
  );
}
