import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { localName } from '../../lib/localName';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { useRoles, type Role } from './users';

interface PermissionGroup {
  module: string;
  permissions: { code: string; nameEn: string; nameAr: string; descriptionEn: string; descriptionAr: string }[];
}

/** What each role may do. The six built-in roles cannot be changed (US-01-08). */
export function RolesPage() {
  const { t } = useTranslation('users');
  const roles = useRoles();
  const { get, set } = useUrlFilters();
  const language = usePreferences((s) => s.language);
  return (
    <>
      <PageHeader title={t('rolesPage.title')} description={t('rolesPage.help')} />
      <QueryView query={roles}>
        {(list) => {
          const role = list.find((r) => r.id === get('role')) ?? list[0];
          return (
            <>
              <div className="mb-6 max-w-sm">
                <SelectField label={t('role')} value={role.id} onChange={(e) => set({ role: e.target.value })}>
                  {list.map((r) => (
                    <option key={r.id} value={r.id}>
                      {localName(r, language)}
                    </option>
                  ))}
                </SelectField>
              </div>
              <RolePermissions key={role.id} role={role} />
            </>
          );
        }}
      </QueryView>
    </>
  );
}

function RolePermissions({ role }: { role: Role }) {
  const { t } = useTranslation('users');
  const language = usePreferences((s) => s.language);
  const detail = useQuery({ queryKey: ['org', 'roles', role.id], queryFn: () => apiFetch<{ permissions: string[] }>(`/roles/${role.id}`) });
  const catalog = useQuery({ queryKey: ['org', 'permissions'], queryFn: () => apiFetch<PermissionGroup[]>('/permissions') });
  return (
    <QueryView query={catalog}>
      {(groups) => (
        <QueryView query={detail}>
          {({ permissions }) =>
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
      )}
    </QueryView>
  );
}
