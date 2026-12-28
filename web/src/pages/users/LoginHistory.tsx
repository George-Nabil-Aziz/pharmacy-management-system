import { useTranslation } from 'react-i18next';
import { formatDateTime } from '../../lib/format';
import { useCursorList } from '../../lib/useCursorList';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { DataTable } from '../../ui/DataTable';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { USERS } from './users';

interface LoginAttempt {
  id: string;
  occurredAt: string;
  ipAddress: string | null;
  userAgent: string | null;
  outcome: 'Succeeded' | 'Failed' | 'Locked' | 'MfaRequired' | 'MfaFailed';
}

const TONES = { Succeeded: 'good', Failed: 'warning', Locked: 'danger', MfaRequired: 'neutral', MfaFailed: 'warning' } as const;

export function LoginHistory({ userId }: { userId: string }) {
  const { t } = useTranslation('users');
  const format = useFormatSettings();
  const attempts = useCursorList<LoginAttempt>([...USERS, 'logins', userId], `/users/${userId}/login-attempts`, { limit: 10 });
  return (
    <Section title={t('logins.title')}>
      <QueryView query={attempts}>
        {(rows) => (
          <DataTable
            caption={t('logins.title')}
            rows={rows}
            empty={t('logins.empty')}
            columns={[
              { header: t('logins.time'), cell: (a) => <bdi>{formatDateTime(a.occurredAt, format)}</bdi> },
              { header: t('logins.outcome'), cell: (a) => <Badge tone={TONES[a.outcome]}>{t(`logins.outcomes.${a.outcome}`)}</Badge> },
              { header: t('ipAddress'), cell: (a) => <bdi dir="ltr">{a.ipAddress}</bdi> },
              { header: t('logins.browser'), cell: (a) => <bdi dir="ltr" className="text-sm break-all text-muted">{a.userAgent}</bdi> },
            ]}
          />
        )}
      </QueryView>
      <LoadMore query={attempts} />
    </Section>
  );
}
