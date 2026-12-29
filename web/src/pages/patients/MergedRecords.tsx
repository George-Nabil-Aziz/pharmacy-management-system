import { useTranslation } from 'react-i18next';
import { formatDateTime } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Facts, Section } from '../../ui/Section';
import { NationalId } from './NationalId';
import type { MergedRecord } from './patients';
import { usePersonDetails } from './personDetails';

/** What the files said that were merged into this one (US-07-15): another phone or spelling is still worth knowing. */
export function MergedRecords({ records }: { records: MergedRecord[] }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const details = usePersonDetails();
  return (
    <Section title={t('merge.records')}>
      <p className="mb-3 text-muted">{t('merge.recordsHelp')}</p>
      <div className="space-y-3">
        {records.map((r) => (
          <Facts
            key={r.id}
            items={[
              ...details(r)
                .filter((d) => d.value !== null)
                .map((d) => ({ label: d.label, value: d.field === 'nationalIdMasked' ? <NationalId patientId={r.id} masked={r.nationalIdMasked!} /> : <bdi dir={d.dir}>{d.value}</bdi> })),
              { label: t('merge.mergedAt'), value: <bdi>{formatDateTime(r.mergedAt, format)}</bdi> },
              ...(r.mergeReason ? [{ label: t('merge.reason'), value: <bdi>{r.mergeReason}</bdi> }] : []),
            ]}
          />
        ))}
      </div>
    </Section>
  );
}
