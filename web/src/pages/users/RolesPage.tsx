import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { z } from 'zod';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { useCan } from '../../auth/session';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { ROLES, roleNames, usePermissionGroups, useRoles, type Role, type RoleDetail } from './users';

/** What each role may do. The six built-in roles are fixed (US-01-08); custom roles are added beside them (US-01-09). */
export function RolesPage() {
  const { t } = useTranslation('users');
  const roles = useRoles();
  const { get, set } = useUrlFilters();
  const language = usePreferences((s) => s.language);
  const mayManage = useCan('identity.roles.manage');
  const [deleted, setDeleted] = useState(false);
  return (
    <>
      <PageHeader title={t('rolesPage.title')} description={t('rolesPage.help')}>
        {mayManage && <ButtonLink to="/settings/roles/new">{t('rolesPage.add')}</ButtonLink>}
      </PageHeader>
      <div className="mb-4 empty:hidden">{deleted && <Alert>{t('rolesPage.deleted')}</Alert>}</div>
      <QueryView query={roles}>
        {(list) => {
          const role = list.find((r) => r.id === get('role')) ?? list[0];
          return (
            <>
              <div className="mb-6 max-w-sm">
                <SelectField
                  label={t('role')}
                  value={role.id}
                  onChange={(e) => {
                    setDeleted(false);
                    set({ role: e.target.value });
                  }}
                >
                  {[true, false].map(
                    (isSystem) =>
                      list.some((r) => (r.systemCode !== null) === isSystem) && (
                        <optgroup key={String(isSystem)} label={t(isSystem ? 'rolesPage.builtIn' : 'rolesPage.custom')}>
                          {list
                            .filter((r) => (r.systemCode !== null) === isSystem)
                            .map((r) => (
                              <option key={r.id} value={r.id}>
                                {localName(r, language)}
                              </option>
                            ))}
                        </optgroup>
                      ),
                  )}
                </SelectField>
              </div>
              <RoleView
                key={role.id}
                role={role}
                mayManage={mayManage}
                onDeleted={() => {
                  set({ role: '' });
                  setDeleted(true);
                }}
              />
            </>
          );
        }}
      </QueryView>
    </>
  );
}

function RoleView({ role, mayManage, onDeleted }: { role: Role; mayManage: boolean; onDeleted: () => void }) {
  const { t } = useTranslation('users');
  const language = usePreferences((s) => s.language);
  const saved = useHistoryMessage() === 'roleSaved';
  const { query, reload } = useRecord<RoleDetail>([...ROLES, role.id], `/roles/${role.id}`);
  const catalog = usePermissionGroups();
  const queries = useQueryClient();
  const [open, setOpen] = useState<'clone' | 'delete' | null>(null);

  const remove = async ({ etag }: Versioned<RoleDetail>) => {
    await apiFetch(`/roles/${role.id}`, { method: 'DELETE', ifMatch: etag ?? undefined });
    onDeleted();
    void queries.invalidateQueries({ queryKey: ROLES, exact: true });
  };

  return (
    <QueryView query={query}>
      {(record) => {
        const { permissions, description, userCount, maxDiscountPercent } = record.data;
        return (
          <>
            <div className="mb-4 empty:hidden">{saved && <Alert>{t('messages.saved')}</Alert>}</div>
            <Section
              title={localName(role, language)}
              actions={
                mayManage && (
                  <>
                    <Button variant="secondary" onClick={() => setOpen('clone')}>
                      {t('rolesPage.clone')}
                    </Button>
                    {role.systemCode === null && (
                      <ButtonLink variant="secondary" to={`/settings/roles/${role.id}/edit`}>
                        {t('rolesPage.edit')}
                      </ButtonLink>
                    )}
                    {role.systemCode === null && (
                      <Button variant="danger" onClick={() => setOpen('delete')}>
                        {t('rolesPage.delete')}
                      </Button>
                    )}
                  </>
                )
              }
            >
              <Facts
                items={[
                  { label: t('rolesPage.users'), value: userCount },
                  ...(description ? [{ label: t('rolesPage.description'), value: <bdi>{description}</bdi> }] : []),
                  ...(maxDiscountPercent === null ? [] : [{ label: t('rolesPage.discount'), value: <bdi>{`${maxDiscountPercent}%`}</bdi> }]),
                ]}
              />
            </Section>
            <QueryView query={catalog}>
              {(groups) =>
                groups
                  .map((g) => ({ ...g, permissions: g.permissions.filter((p) => permissions.includes(p.code)) }))
                  .filter((g) => g.permissions.length > 0)
                  .map((g) => (
                    <Section key={g.module} title={t(`modules.${g.module}`)}>
                      <ul className="grid gap-x-8 gap-y-3 rounded-md border border-line bg-surface p-4 sm:grid-cols-2 lg:grid-cols-3">
                        {g.permissions.map((p) => (
                          <li key={p.code}>
                            {localName(p, language)}
                            <span className="block text-sm text-muted">{language === 'ar' ? p.descriptionAr : p.descriptionEn}</span>
                          </li>
                        ))}
                      </ul>
                    </Section>
                  ))
              }
            </QueryView>
            {open === 'clone' && <CloneDialog role={role} onClose={() => setOpen(null)} />}
            {open === 'delete' && (
              <ConfirmDialog title={t('rolesPage.delete')} confirmLabel={t('rolesPage.delete')} danger onClose={() => setOpen(null)} onReload={reload} onConfirm={() => remove(record)}>
                <p>{t('rolesPage.deleteHelp', { name: localName(role, language) })}</p>
              </ConfirmDialog>
            )}
          </>
        );
      }}
    </QueryView>
  );
}

/** A copy with another name; it is then changed on the page of the new role. */
function CloneDialog({ role, onClose }: { role: Role; onClose: () => void }) {
  const { t } = useTranslation('users');
  const navigate = useNavigate();
  const queries = useQueryClient();
  const { field, onSubmit, failure, busy } = useApiForm(z.object(roleNames), { nameAr: '', nameEn: '' }, async (body) => {
    const { data } = await apiFetchWithEtag<RoleDetail>(`/roles/${role.id}/clone`, { method: 'POST', body });
    void queries.invalidateQueries({ queryKey: ROLES, exact: true });
    await navigate(`/settings/roles/${data.id}/edit`);
  });
  return (
    <FormDialog title={t('rolesPage.clone')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('rolesPage.clone')}>
      <p>{t('rolesPage.cloneHelp')}</p>
      <TextField label={t('rolesPage.nameAr')} dir="rtl" autoComplete="off" {...field('nameAr')} />
      <TextField label={t('rolesPage.nameEn')} dir="ltr" autoComplete="off" {...field('nameEn')} />
    </FormDialog>
  );
}
