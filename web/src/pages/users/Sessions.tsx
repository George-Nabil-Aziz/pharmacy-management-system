import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { formatDateTime } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';

interface Session {
  id: string;
  /** From the server, in English: "Chrome on Windows". */
  deviceLabel: string;
  ipAddress: string | null;
  createdAt: string;
  lastActivityAt: string;
  isCurrent: boolean;
}

interface Props {
  title: string;
  /** `/auth/sessions` for one's own, `/users/{id}/sessions` for another user. */
  path: string;
  canEnd: boolean;
  /** Action that ends all of them. */
  actions?: ReactNode;
}

/** Where a user is signed in, with a button to end each session except the one in use. */
export function Sessions({ title, path, canEnd, actions }: Props) {
  const { t } = useTranslation('users');
  const format = useFormatSettings();
  const [ending, setEnding] = useState<Session | null>(null);
  const sessions = useQuery({ queryKey: ['org', 'sessions', path], queryFn: () => apiFetch<Session[]>(path), staleTime: 0 });
  const device = ({ deviceLabel }: Session) => {
    const [browser, system] = deviceLabel.split(' on ');
    return deviceLabel === 'Unknown device' ? t('sessions.unknownDevice') : system ? t('sessions.device', { browser, system }) : browser;
  };
  return (
    <Section title={title} actions={actions}>
      <QueryView query={sessions}>
        {(rows) => (
          <DataTable
            caption={title}
            rows={rows}
            empty={t('sessions.empty')}
            columns={[
              { header: t('sessions.deviceHeader'), cell: (s) => <bdi>{device(s)}</bdi> },
              { header: t('ipAddress'), cell: (s) => <bdi dir="ltr">{s.ipAddress}</bdi> },
              { header: t('sessions.started'), cell: (s) => <bdi>{formatDateTime(s.createdAt, format)}</bdi> },
              { header: t('sessions.lastActivity'), cell: (s) => <bdi>{formatDateTime(s.lastActivityAt, format)}</bdi> },
              {
                header: t('sessions.action'),
                cell: (s) =>
                  s.isCurrent ? (
                    <Badge tone="good">{t('sessions.current')}</Badge>
                  ) : (
                    canEnd && (
                      <Button variant="secondary" onClick={() => setEnding(s)}>
                        {t('sessions.end')}
                      </Button>
                    )
                  ),
              },
            ]}
          />
        )}
      </QueryView>
      {ending && (
        <ConfirmDialog
          title={t('sessions.end')}
          confirmLabel={t('sessions.end')}
          danger
          onClose={() => setEnding(null)}
          onConfirm={async () => {
            await apiFetch(`${path}/${ending.id}`, { method: 'DELETE' });
            await sessions.refetch();
          }}
        >
          <p>{t('sessions.endHelp', { device: device(ending) })}</p>
        </ConfirmDialog>
      )}
    </Section>
  );
}
