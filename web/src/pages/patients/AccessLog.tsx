import { useTranslation } from 'react-i18next';
import { formatDateTime } from '../../lib/format';
import { useCursorList } from '../../lib/useCursorList';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable } from '../../ui/DataTable';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { PATIENTS } from './patients';

interface Entry {
  id: string;
  userName: string;
  branchName: string | null;
  dataCategories: string[];
  occurredAt: string;
}

/** Who saw the medical data of a patient (US-07-05). */
export function AccessLog({ patientId }: { patientId: string }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const entries = useCursorList<Entry>([...PATIENTS, 'access-log', patientId], `/patients/${patientId}/access-logs`, { limit: 20 });
  return (
    <Section title={t('accessLog.title')}>
      <QueryView query={entries}>
        {(rows) => (
          <DataTable
            caption={t('accessLog.title')}
            rows={rows}
            empty={t('accessLog.empty')}
            columns={[
              { header: t('date'), cell: (e) => <bdi>{formatDateTime(e.occurredAt, format)}</bdi> },
              { header: t('accessLog.user'), cell: (e) => <bdi>{e.userName}</bdi> },
              { header: t('accessLog.data'), cell: (e) => e.dataCategories.map((c) => t(`accessLog.categories.${c}`)).join(format.language === 'ar' ? '، ' : ', ') },
              { header: t('accessLog.branch'), cell: (e) => <bdi>{e.branchName ?? t('accessLog.noBranch')}</bdi> },
            ]}
          />
        )}
      </QueryView>
      <LoadMore query={entries} />
    </Section>
  );
}
