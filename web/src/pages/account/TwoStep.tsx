import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { formatDateTime } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { Dialog } from '../../ui/Dialog';
import { TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { anyCode, MFA_STATUS, type MfaStatus } from '../auth/mfa';
import { RecoveryCodes } from '../auth/RecoveryCodes';

const both = z.object({ currentPassword: z.string().min(1, 'COMMON.REQUIRED'), code: anyCode });

/** Two-step sign-in of the user's own account: its state, new recovery codes, and turning it off (US-01-19). */
export function TwoStep() {
  const { t } = useTranslation('auth');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const status = useQuery({ queryKey: MFA_STATUS, queryFn: () => apiFetch<MfaStatus>('/auth/mfa'), staleTime: 0 });
  const [open, setOpen] = useState<'codes' | 'off' | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);
  const changed = () => void queries.invalidateQueries({ queryKey: MFA_STATUS });
  return (
    <>
      <QueryView query={status}>
        {({ available, enabled, enabledAt, recoveryCodesLeft, requiredByPolicy }) => (
          <Section
            title={t('mfa.title')}
            actions={
              enabled ? (
                <>
                  <Button variant="secondary" onClick={() => setOpen('codes')}>
                    {t('mfa.newCodes')}
                  </Button>
                  {!requiredByPolicy && (
                    <Button variant="danger" onClick={() => setOpen('off')}>
                      {t('mfa.turnOff')}
                    </Button>
                  )}
                </>
              ) : (
                available && (
                  <ButtonLink variant="secondary" to="/two-step">
                    {t('mfa.turnOn')}
                  </ButtonLink>
                )
              )
            }
          >
            {!available && <Alert tone="warning">{t('mfa.unavailable')}</Alert>}
            {enabled && recoveryCodesLeft <= 3 && <Alert tone="warning">{t('mfa.fewCodes')}</Alert>}
            <Facts
              items={[
                { label: t('mfa.state'), value: <Badge tone={enabled ? 'good' : 'neutral'}>{t(enabled ? 'mfa.on' : 'mfa.off')}</Badge> },
                ...(enabled ? [{ label: t('mfa.since'), value: <bdi>{formatDateTime(enabledAt!, format)}</bdi> }, { label: t('mfa.codesLeft'), value: recoveryCodesLeft }] : []),
                ...(requiredByPolicy ? [{ label: t('mfa.rule'), value: t('mfa.ruleText') }] : []),
              ]}
            />
          </Section>
        )}
      </QueryView>
      {open === 'codes' && (
        <BothFactorsDialog
          title={t('mfa.newCodes')}
          help={t('mfa.newCodesHelp')}
          onClose={() => setOpen(null)}
          onSubmit={async (body) => {
            setCodes((await apiFetch<{ codes: string[] }>('/auth/mfa/recovery-codes', { method: 'POST', body })).codes);
            changed();
          }}
        />
      )}
      {open === 'off' && (
        <BothFactorsDialog
          title={t('mfa.turnOff')}
          help={t('mfa.turnOffHelp')}
          danger
          onClose={() => setOpen(null)}
          onSubmit={async (body) => {
            await apiFetch('/auth/mfa/totp', { method: 'DELETE', body });
            changed();
          }}
        />
      )}
      {codes && (
        <Dialog title={t('mfa.recoveryTitle')} onClose={() => setCodes(null)}>
          <RecoveryCodes codes={codes} onDone={() => setCodes(null)} />
        </Dialog>
      )}
    </>
  );
}

interface DialogProps {
  title: string;
  help: string;
  danger?: boolean;
  onSubmit: (body: z.infer<typeof both>) => Promise<void>;
  onClose: () => void;
}

function BothFactorsDialog({ title, help, danger, onSubmit, onClose }: DialogProps) {
  const { t } = useTranslation('auth');
  const form = useApiForm(both, { currentPassword: '', code: '' }, async (body) => {
    await onSubmit(body);
    onClose();
  });
  return (
    <FormDialog title={title} onSubmit={form.onSubmit} failure={form.failure} busy={form.busy} onClose={onClose} submitLabel={title} danger={danger}>
      <p>{help}</p>
      <TextField label={t('currentPassword')} type="password" dir="ltr" autoComplete="current-password" data-autofocus {...form.field('currentPassword')} />
      <TextField label={t('mfa.anyCode')} dir="ltr" autoComplete="one-time-code" {...form.field('code')} />
    </FormDialog>
  );
}
