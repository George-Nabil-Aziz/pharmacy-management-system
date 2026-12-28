import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { useSession } from '../../auth/session';
import { formatDateTime } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { BranchesDialog, ProfileDialog, RolesDialog } from './EditUserDialogs';
import { LoginHistory } from './LoginHistory';
import { Sessions } from './Sessions';
import { DeactivateDialog, ResetPasswordDialog } from './StatusDialogs';
import { TemporaryPassword } from './TemporaryPassword';
import { canManage, OWNER, useGrantableRoles, USERS, type User } from './users';
import { UserStatus } from './UserStatus';

export function UserPage() {
  const { userId } = useParams() as { userId: string };
  const { query, version, reload, saved } = useRecord<User>([...USERS, 'detail', userId], `/users/${userId}`);
  return (
    <QueryView query={query}>
      {(user) => <UserView key={userId} user={user} version={version} onReload={reload} onSaved={saved} />}
    </QueryView>
  );
}

type Open = 'profile' | 'roles' | 'branches' | 'scope' | 'deactivate' | 'reactivate' | 'unlock' | 'reset' | 'resend' | 'revoke' | 'endSessions' | 'mfaReset';

interface ViewProps {
  user: Versioned<User>;
  version: number;
  onReload: () => Promise<void>;
  onSaved: (user: Versioned<User>) => void;
}

function UserView({ user, version, onReload, onSaved }: ViewProps) {
  const { t } = useTranslation('users');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const me = useSession((s) => s.me!);
  const invited = useHistoryMessage() === 'invited';
  const [open, setOpen] = useState<Open | null>(null);
  const [message, setMessage] = useState<string | null>(invited ? 'messages.invited' : null);
  const [password, setPassword] = useState<string | null>(null);

  const u = user.data;
  const self = u.id === me.userId;
  const managed = canManage(me, u);
  const isOwner = me.roles.includes(OWNER);
  const targetIsOwner = u.roles.some((r) => r.systemCode === OWNER);
  const canSignIn = u.status === 'Active' || u.status === 'Locked';
  const may = (permission: string) => managed && me.permissions.includes(permission);
  const mayUpdate = me.permissions.includes('identity.users.update');
  const roles = useGrantableRoles(may('identity.users.update') && me.permissions.includes('identity.roles.read'));

  const close = () => setOpen(null);
  const finish = (text: string) => {
    close();
    setMessage(text);
    void queries.invalidateQueries({ queryKey: [...USERS, 'list'] });
  };
  /** After an action that answers without the user. */
  const refresh = async (text: string) => {
    finish(text);
    await onReload();
    void queries.invalidateQueries({ queryKey: [...USERS, 'logins'] });
    void queries.invalidateQueries({ queryKey: ['org', 'sessions'] });
  };
  const edit = {
    user,
    onClose: close,
    onReload,
    onSaved: (record: Versioned<User>) => {
      onSaved(record);
      finish('messages.saved');
    },
  };
  const post = (path: string, method = 'POST') => apiFetch(`/users/${u.id}${path}`, { method });
  const branchName = (id: string) => me.branches.find((b) => b.id === id)?.name ?? t('otherBranch');

  /** Actions that only need a yes. */
  const confirmations = {
    reactivate: { danger: false, run: () => post('/reactivate') },
    unlock: { danger: false, run: () => post('/unlock') },
    resend: { danger: false, run: () => post('/invitation/resend') },
    revoke: { danger: true, run: () => post('/invitation', 'DELETE') },
    endSessions: { danger: true, run: () => post('/sessions', 'DELETE') },
    mfaReset: { danger: true, run: () => post('/mfa', 'DELETE') },
    scope: {
      danger: false,
      run: () => apiFetchWithEtag(`/users/${u.id}/scope`, { method: 'PUT', body: { allBranches: !u.allBranches }, ifMatch: user.etag ?? undefined }),
    },
  };
  const confirmation = open !== null && open in confirmations ? (open as keyof typeof confirmations) : null;
  const confirmationText = confirmation === 'scope' ? (u.allBranches ? 'scopeLimited' : 'scopeAll') : confirmation;

  const button = (action: Open, label: string, danger = false) => (
    <Button variant={danger ? 'danger' : 'secondary'} onClick={() => setOpen(action)}>
      {t(label)}
    </Button>
  );

  return (
    <>
      <PageHeader title={u.fullName} description={<UserStatus status={u.status} />}>
        {canSignIn && may('identity.users.reset-password') && button('reset', 'resetPassword')}
        {u.mfaEnabled && may('identity.users.reset-password') && button('mfaReset', 'confirm.mfaReset.action')}
        {u.status === 'Locked' && may('identity.users.update') && button('unlock', 'confirm.unlock.action')}
        {u.status === 'Invited' && may('identity.users.create') && button('resend', 'confirm.resend.action')}
        {u.status === 'Invited' && may('identity.users.create') && button('revoke', 'confirm.revoke.action', true)}
        {u.status === 'Deactivated' && may('identity.users.deactivate') && button('reactivate', 'confirm.reactivate.action')}
        {canSignIn && may('identity.users.deactivate') && button('deactivate', 'deactivate', true)}
      </PageHeader>
      <div className="mb-4 empty:hidden">{message && <Alert>{t(message)}</Alert>}</div>
      {password && <TemporaryPassword password={password} onDone={() => setPassword(null)} />}
      {self && (
        <p className="mb-4">
          {t('thisIsYou')}{' '}
          <Link to="/settings/account" className="text-accent underline">
            {t('account.title')}
          </Link>
        </p>
      )}

      <Section title={t('details')} actions={(managed || self) && mayUpdate && button('profile', 'editProfile')}>
        <Facts
          items={[
            { label: t('email'), value: <bdi dir="ltr">{u.email}</bdi> },
            { label: t('phone'), value: u.phoneNumber ? <bdi dir="ltr">{u.phoneNumber}</bdi> : t('common:none') },
            { label: t('preferredLanguage'), value: t(`languages.${u.preferredLanguage}`) },
            { label: t('twoStep'), value: t(u.mfaEnabled ? 'common:yes' : 'common:no') },
            { label: t('createdAt'), value: <bdi>{formatDateTime(u.createdAt, format)}</bdi> },
            ...(u.status === 'Locked' && u.lockedUntil ? [{ label: t('lockedUntil'), value: <bdi>{formatDateTime(u.lockedUntil, format)}</bdi> }] : []),
            ...(u.mustChangePassword ? [{ label: t('password'), value: t('mustChangePassword') }] : []),
          ]}
        />
      </Section>

      <Section
        title={t('access')}
        actions={
          <>
            {may('identity.users.update') && roles.data && button('roles', 'changeRoles')}
            {may('org.branch-assignments.manage') && button('branches', 'changeBranches')}
            {isOwner && !targetIsOwner && may('org.branch-assignments.manage') && button('scope', u.allBranches ? 'confirm.scopeLimited.action' : 'confirm.scopeAll.action')}
          </>
        }
      >
        <Facts
          items={[
            { label: t('roles'), value: <Names values={u.roles.map((r) => localName(r, format.language))} /> },
            {
              label: t('branches'),
              value: u.allBranches ? t('allBranches') : <Names values={u.branches.map((b) => (b.isDefault && u.branches.length > 1 ? t('isDefault', { name: branchName(b.branchId) }) : branchName(b.branchId)))} />,
            },
          ]}
        />
      </Section>

      {(managed || self) && me.permissions.includes('identity.sessions.read') && (
        <Sessions
          title={t('sessions.title')}
          path={`/users/${u.id}/sessions`}
          canEnd={me.permissions.includes('identity.sessions.revoke')}
          actions={may('identity.sessions.revoke') && button('endSessions', 'confirm.endSessions.action', true)}
        />
      )}
      {(managed || self) && <LoginHistory userId={u.id} />}

      {open === 'profile' && <ProfileDialog key={version} {...edit} />}
      {open === 'roles' && <RolesDialog key={version} roles={roles.data!} {...edit} />}
      {open === 'branches' && <BranchesDialog key={version} {...edit} />}
      {open === 'deactivate' && <DeactivateDialog userId={u.id} onClose={close} onDone={() => void refresh('messages.deactivated')} />}
      {open === 'reset' && (
        <ResetPasswordDialog
          userId={u.id}
          onClose={close}
          onDone={(temporary) => {
            setPassword(temporary ?? null);
            void refresh(temporary ? 'messages.passwordReset' : 'messages.resetSent');
          }}
        />
      )}
      {confirmation && (
        <ConfirmDialog
          title={t(`confirm.${confirmationText}.action`)}
          confirmLabel={t(`confirm.${confirmationText}.action`)}
          danger={confirmations[confirmation].danger}
          onClose={close}
          onReload={onReload}
          onConfirm={async () => {
            await confirmations[confirmation].run();
            await refresh(`confirm.${confirmationText}.done`);
          }}
        >
          <p>{t(`confirm.${confirmationText}.help`)}</p>
        </ConfirmDialog>
      )}
    </>
  );
}

function Names({ values }: { values: string[] }) {
  const { t } = useTranslation();
  if (values.length === 0) return t('none');
  return (
    <ul>
      {values.map((v) => (
        <li key={v}>
          <bdi>{v}</bdi>
        </li>
      ))}
    </ul>
  );
}
