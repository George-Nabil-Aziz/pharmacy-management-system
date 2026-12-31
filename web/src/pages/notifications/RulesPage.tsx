import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useSession } from '../../auth/session';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { CheckboxField, CheckboxGroup, SelectField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { NOTIFICATION_TYPES } from './notifications';

interface Rule {
  type: string;
  source: 'Default' | 'Organization' | 'Branch';
  mandatory: boolean;
  personal: boolean;
  enabled: boolean;
  /** Codes of built-in roles and ids of custom ones. */
  recipientRoles: string[];
  recipientUserIds: string[];
  possibleRoles: string[];
  possibleUserIds: string[];
  deliveryMode: 'Immediate' | 'DailyDigest';
  /** `InApp` always, and `Email` when it is also sent by e-mail. */
  channels: string[];
  /** Null when this level has no rule of its own. */
  etag: string | null;
}

interface Rules {
  items: Rule[];
  roles: { value: string; nameEn: string; nameAr: string }[];
  users: { id: string; name: string }[];
}

const OWNER = 'OWNER';

/** Who receives which notification, for the whole pharmacy or for one branch (US-10-11). */
export function RulesPage() {
  const { t } = useTranslation('notifications');
  const language = usePreferences((s) => s.language);
  const me = useSession((s) => s.me!);
  const { get, set } = useUrlFilters();
  // Without all branches there is no right to the rules of the whole pharmacy.
  const branchId = get('branch') || (me.allBranches ? '' : (me.branches[0]?.id ?? ''));
  const path = branchId ? `/branches/${branchId}/notification-rules` : '/notification-rules';
  const rules = useQuery({ queryKey: ['org', 'notificationRules', branchId], queryFn: () => apiFetch<Rules>(path), staleTime: 0, enabled: branchId !== '' || me.allBranches });
  const [open, setOpen] = useState<{ action: 'edit' | 'remove'; type: string } | null>(null);
  const queries = useQueryClient();
  const reload = () => queries.invalidateQueries({ queryKey: ['org', 'notificationRules'] });
  const close = () => setOpen(null);

  return (
    <>
      <PageHeader title={t('rules.title')} description={t('rules.help')} />
      <div className="mb-6 max-w-sm">
        <SelectField label={t('rules.scope')} value={branchId} onChange={(e) => set({ branch: e.target.value })}>
          {me.allBranches && <option value="">{t('rules.organization')}</option>}
          {me.branches.map((b) => (
            <option key={b.id} value={b.id}>
              {b.name}
            </option>
          ))}
        </SelectField>
      </div>
      <QueryView query={rules}>
        {({ items, roles, users }) => {
          const roleName = (value: string) => localName(roles.find((r) => r.value === value)!, language);
          const userName = (id: string) => users.find((u) => u.id === id)!.name;
          const chosen = open && items.find((r) => r.type === open.type);
          return (
            <>
              <ul className="divide-y divide-line rounded-md border border-line bg-surface">
                {items.map((rule) => {
                  const title = t(`${NOTIFICATION_TYPES[rule.type]}.title`);
                  const recipients = [...rule.recipientRoles.map(roleName), ...rule.recipientUserIds.map(userName)];
                  return (
                    <li key={rule.type} className="flex flex-wrap items-start gap-3 p-4">
                      <div className="min-w-0 flex-1 basis-60">
                        <p className="flex flex-wrap items-center gap-2">
                          <span className="font-semibold">{title}</span>
                          {!rule.enabled && <Badge tone="warning">{t('rules.off')}</Badge>}
                          {rule.enabled && rule.deliveryMode === 'DailyDigest' && <Badge tone="neutral">{t('rules.modes.DailyDigest')}</Badge>}
                          {rule.enabled && rule.channels.includes('Email') && <Badge tone="neutral">{t('rules.email')}</Badge>}
                          {rule.etag !== null && <Badge tone="neutral">{t('rules.changed')}</Badge>}
                        </p>
                        {rule.enabled && <p className="text-sm text-muted">{rule.personal ? t('rules.personal') : recipients.length ? recipients.map((r) => `\u2068${r}\u2069`).join(t('rules.separator')) : t('rules.nobody')}</p>}
                      </div>
                      <div className="flex flex-wrap gap-2">
                        {branchId && rule.etag !== null && (
                          <Button variant="quiet" aria-label={t('rules.removeOf', { title })} onClick={() => setOpen({ action: 'remove', type: rule.type })}>
                            {t('rules.remove')}
                          </Button>
                        )}
                        <Button variant="secondary" aria-label={t('rules.editOf', { title })} onClick={() => setOpen({ action: 'edit', type: rule.type })}>
                          {t('rules.edit')}
                        </Button>
                      </div>
                    </li>
                  );
                })}
              </ul>
              {open?.action === 'edit' && chosen && (
                <RuleDialog key={chosen.etag} rule={chosen} path={`${path}/${chosen.type}`} onClose={close} onReload={reload}
                  roles={chosen.possibleRoles.map((value) => ({ value, label: roleName(value) }))} users={chosen.possibleUserIds.map((value) => ({ value, label: userName(value) }))} />
              )}
              {open?.action === 'remove' && chosen && (
                <ConfirmDialog
                  title={t('rules.removeOf', { title: t(`${NOTIFICATION_TYPES[chosen.type]}.title`) })}
                  confirmLabel={t('rules.remove')}
                  onClose={close}
                  onConfirm={async () => {
                    await apiFetch(`${path}/${chosen.type}`, { method: 'DELETE' });
                    await reload();
                    close();
                  }}
                >
                  <p>{t('rules.removeHelp')}</p>
                </ConfirmDialog>
              )}
            </>
          );
        }}
      </QueryView>
    </>
  );
}

const schema = z.object({ enabled: z.boolean(), recipientRoles: z.array(z.string()), recipientUserIds: z.array(z.string()), deliveryMode: z.enum(['Immediate', 'DailyDigest']), email: z.boolean() });

interface DialogProps {
  rule: Rule;
  path: string;
  roles: { value: string; label: string }[];
  users: { value: string; label: string }[];
  onClose: () => void;
  onReload: () => Promise<void>;
}

/** Only roles and users with the permission of the type are offered. Owners always keep the mandatory ones. */
function RuleDialog({ rule, path, roles, users, onClose, onReload }: DialogProps) {
  const { t } = useTranslation('notifications');
  const saved = { enabled: rule.enabled, recipientRoles: rule.recipientRoles, recipientUserIds: rule.recipientUserIds, deliveryMode: rule.deliveryMode, email: rule.channels.includes('Email') };
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(schema, saved, async ({ email, ...values }) => {
    const recipientRoles = rule.mandatory ? [...new Set([OWNER, ...values.recipientRoles])] : values.recipientRoles;
    await apiFetch(path, { method: 'PUT', body: { ...values, enabled: rule.mandatory || values.enabled, recipientRoles, channels: email ? ['InApp', 'Email'] : ['InApp'] }, ifMatch: rule.etag ?? undefined });
    await onReload();
    onClose();
  });
  return (
    <FormDialog title={t(`${NOTIFICATION_TYPES[rule.type]}.title`)} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      {rule.mandatory ? <p>{t('rules.mandatory')}</p> : <CheckboxField label={t('rules.enabled')} {...register('enabled')} />}
      {rule.personal ? (
        <p>{t('rules.personalHelp')}</p>
      ) : (
        <>
          <CheckboxGroup label={t('rules.roles')} error={errorOf('recipientRoles')} options={rule.mandatory ? roles.filter((r) => r.value !== OWNER) : roles} {...register('recipientRoles')} />
          <CheckboxGroup label={t('rules.users')} error={errorOf('recipientUserIds')} options={users} {...register('recipientUserIds')} />
          <p className="text-sm text-muted">{t('rules.possible')}</p>
        </>
      )}
      {!rule.mandatory && (
        <SelectField label={t('rules.when')} error={errorOf('deliveryMode')} {...register('deliveryMode')}>
          <option value="Immediate">{t('rules.modes.Immediate')}</option>
          <option value="DailyDigest">{t('rules.modes.DailyDigest')}</option>
        </SelectField>
      )}
      <CheckboxField label={t('rules.alsoEmail')} {...register('email')} />
      <p className="text-sm text-muted">{t('rules.emailHelp')}</p>
    </FormDialog>
  );
}
