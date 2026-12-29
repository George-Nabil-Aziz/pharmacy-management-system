import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { CheckboxGroup } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { NOTIFICATION_TYPES } from '../notifications/notifications';

interface Preferences {
  email: string;
  emailConfirmed: boolean;
  /** The pharmacy sends notifications by e-mail. */
  emailEnabled: boolean;
  items: { type: string; emailOptOut: boolean }[];
}

const KEY = ['me', 'notification-preferences'];
const PATH = '/me/notification-preferences';

/** Which notifications the user wants by e-mail, and the confirmation of the address (US-10-15). Nothing is shown while the pharmacy sends none. */
export function EmailNotifications() {
  const { t } = useTranslation(['notifications', 'common']);
  const queries = useQueryClient();
  const preferences = useQuery({ queryKey: KEY, queryFn: () => apiFetchWithEtag<Preferences>(PATH), staleTime: 0 });
  const [editing, setEditing] = useState(false);
  const [link, setLink] = useState<'idle' | 'busy' | 'sent'>('idle');
  const [failure, setFailure] = useState<unknown>(null);
  const sendLink = async () => {
    setLink('busy');
    setFailure(null);
    try {
      await apiFetch('/me/email-confirmation', { method: 'POST' });
      setLink('sent');
    } catch (error) {
      setFailure(error);
      setLink('idle');
    }
  };
  if (preferences.data && !preferences.data.data.emailEnabled) return null;
  return (
    <QueryView query={preferences}>
      {({ data, etag }) => {
        const off = data.items.filter((i) => i.emailOptOut);
        return (
          <Section
            title={t('emails.title')}
            actions={
              <Button variant="secondary" onClick={() => setEditing(true)}>
                {t('emails.choose')}
              </Button>
            }
          >
            <div className="space-y-3">
              <p>{t('emails.help')}</p>
              <p className="flex flex-wrap items-center gap-2">
                <bdi dir="ltr">{data.email}</bdi>
                <Badge tone={data.emailConfirmed ? 'good' : 'warning'}>{t(data.emailConfirmed ? 'emails.confirmed' : 'emails.notConfirmed')}</Badge>
              </p>
              <ErrorAlert error={failure} />
              {!data.emailConfirmed &&
                (link === 'sent' ? (
                  <Alert>{t('emails.linkSent')}</Alert>
                ) : (
                  <Alert tone="warning">
                    <p>{t('emails.confirmHelp')}</p>
                    <Button variant="secondary" className="mt-3 text-ink" busy={link === 'busy'} onClick={() => void sendLink()}>
                      {t('emails.sendLink')}
                    </Button>
                  </Alert>
                ))}
              {off.length > 0 && <p className="text-sm text-muted">{t('emails.off', { types: off.map((i) => t(`${NOTIFICATION_TYPES[i.type]}.title`)).join(t('rules.separator')) })}</p>}
            </div>
            {editing && <ChoiceDialog key={etag} items={data.items} etag={etag} onClose={() => setEditing(false)} onReload={() => queries.invalidateQueries({ queryKey: KEY })} />}
          </Section>
        );
      }}
    </QueryView>
  );
}

const schema = z.object({ wanted: z.array(z.string()) });

function ChoiceDialog({ items, etag, onClose, onReload }: { items: Preferences['items']; etag: string | null; onClose: () => void; onReload: () => Promise<void> }) {
  const { t } = useTranslation('notifications');
  const { register, onSubmit, failure, busy } = useApiForm(schema, { wanted: items.filter((i) => !i.emailOptOut).map((i) => i.type) }, async ({ wanted }) => {
    await apiFetch(PATH, { method: 'PUT', body: { emailOptOuts: items.map((i) => i.type).filter((type) => !wanted.includes(type)) }, ifMatch: etag ?? undefined });
    await onReload();
    onClose();
  });
  return (
    <FormDialog title={t('emails.title')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <CheckboxGroup label={t('emails.wanted')} options={items.map((i) => ({ value: i.type, label: t(`${NOTIFICATION_TYPES[i.type]}.title`) }))} {...register('wanted')} />
      <p className="text-sm text-muted">{t('emails.wantedHelp')}</p>
    </FormDialog>
  );
}
