import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { localName } from '../../lib/localName';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { usePreferences } from '../../stores/preferences';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { USER_STATUSES, USERS, useRoles, type User } from './users';
import { UserStatus } from './UserStatus';

export function UsersPage() {
  const { t } = useTranslation('users');
  const language = usePreferences((s) => s.language);
  const branches = useSession((s) => s.me!.branches);
  const canSeeRoles = useCan('identity.roles.read');
  const canCreate = useCan('identity.users.create') && canSeeRoles;
  const roles = useRoles(canSeeRoles);
  const { get, set } = useUrlFilters();
  const filters = { search: get('search'), status: get('status'), roleId: get('roleId'), branchId: get('branchId'), page: get('page') };
  const users = useQuery({
    queryKey: [...USERS, 'list', filters],
    queryFn: () => apiFetch<Page<User>>(withQuery('/users', filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });

  return (
    <>
      <PageHeader title={t('title')}>{canCreate && <ButtonLink to="/settings/users/new">{t('new.title')}</ButtonLink>}</PageHeader>
      <div role="search" className="mb-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SearchField label={t('search')} value={filters.search} onSearch={(text) => set({ search: text })} />
        <SelectField label={t('status')} value={filters.status} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {USER_STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        {canSeeRoles && (
          <SelectField label={t('role')} value={filters.roleId} onChange={(e) => set({ roleId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {roles.data?.map((r) => (
              <option key={r.id} value={r.id}>
                {localName(r, language)}
              </option>
            ))}
          </SelectField>
        )}
        {branches.length > 1 && (
          <SelectField label={t('branch')} value={filters.branchId} onChange={(e) => set({ branchId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {branches.map((b) => (
              <option key={b.id} value={b.id}>
                {b.name}
              </option>
            ))}
          </SelectField>
        )}
      </div>
      <QueryView query={users}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('fullName'),
                  cell: (u) => (
                    <Link to={`/settings/users/${u.id}`} className="text-accent underline">
                      <bdi>{u.fullName}</bdi>
                    </Link>
                  ),
                },
                { header: t('email'), cell: (u) => <bdi dir="ltr">{u.email}</bdi> },
                { header: t('roles'), cell: (u) => u.roles.map((r) => localName(r, language)).join(language === 'ar' ? '، ' : ', ') },
                { header: t('status'), cell: (u) => <UserStatus status={u.status} /> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
