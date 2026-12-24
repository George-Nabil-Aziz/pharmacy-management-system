import { useSession } from '../auth/session';

/** Pages of single records by the entity type the server uses. Each new detail page adds its entry. */
const PAGES: Record<string, { permission: string; path: (id: string) => string }> = {
  User: { permission: 'identity.users.read', path: (id) => `/settings/users/${id}` },
  Branch: { permission: 'org.branches.read', path: (id) => `/settings/branches/${id}` },
  Organization: { permission: 'org.organization.read', path: () => '/settings/organization' },
};

/** The page of a record; null when there is none or the user may not open it. */
export function useEntityPath(): (entity: { type: string; id: string } | null) => string | null {
  const permissions = useSession((s) => s.me?.permissions);
  return (entity) => {
    const page = entity && PAGES[entity.type];
    return page && permissions?.includes(page.permission) ? page.path(entity.id) : null;
  };
}
