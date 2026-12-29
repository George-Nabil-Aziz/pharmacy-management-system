import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useCan, useSession, type Me } from '../../auth/session';
import { toWesternDigits } from '../../lib/format';
import type { Page } from '../../ui/DataTable';

export interface Role {
  id: string;
  /** Null for a custom role. */
  systemCode: string | null;
  nameEn: string;
  nameAr: string;
}

/** A role with what it allows. */
export interface RoleDetail extends Role {
  description: string | null;
  permissions: string[];
  userCount: number;
  /** Null for a built-in role, whose limit is a setting. */
  maxDiscountPercent: number | null;
}

export interface PermissionGroup {
  module: string;
  permissions: { code: string; nameEn: string; nameAr: string; descriptionEn: string; descriptionAr: string }[];
}

export interface BranchAssignment {
  branchId: string;
  isDefault: boolean;
}

export const USER_STATUSES = ['Active', 'Invited', 'Locked', 'Deactivated'] as const;

export interface User {
  id: string;
  email: string;
  fullName: string;
  phoneNumber: string | null;
  preferredLanguage: 'ar' | 'en';
  status: (typeof USER_STATUSES)[number];
  lockedUntil: string | null;
  mustChangePassword: boolean;
  mfaEnabled?: boolean;
  allBranches: boolean;
  roles: Role[];
  branches: BranchAssignment[];
  createdAt: string;
}

export const USERS = ['org', 'users'];
export const ROLES = ['org', 'roles'];
export const OWNER = 'OWNER';

export function useRoles(enabled = true) {
  return useQuery({ queryKey: ROLES, queryFn: () => apiFetch<Role[]>('/roles'), enabled });
}

/** Every permission, by part of the program. */
export function usePermissionGroups() {
  return useQuery({ queryKey: ['org', 'permissions'], queryFn: () => apiFetch<PermissionGroup[]>('/permissions') });
}

const roleName = z.string().trim().min(2, 'IDENTITY.ROLE_NAME_INVALID').max(60, 'IDENTITY.ROLE_NAME_INVALID');

export const roleNames = { nameAr: roleName, nameEn: roleName };

/** All pages: people who left stay in the list, because documents name them, so there can be more than one page (100 is the most). */
async function everybody(): Promise<User[]> {
  const read = (page: number) => apiFetch<Page<User>>(`/users?pageSize=100&page=${page}`);
  const first = await read(1);
  const pages = Math.ceil(first.totalCount / 100);
  const others = await Promise.all(Array.from({ length: Math.max(0, pages - 1) }, (_, i) => read(i + 2)));
  return [first, ...others].flatMap((p) => p.items);
}

/** The users to choose from in a filter; undefined for someone who may not see users. */
export function useUserList(): User[] | undefined {
  const enabled = useCan('identity.users.read');
  return useQuery({ queryKey: [...USERS, 'names'], queryFn: everybody, enabled }).data;
}

/** The name of a user by id; null for someone who may not see users. */
export function useUserNames(): ((id: string) => string) | null {
  const { t } = useTranslation('users');
  const users = useUserList();
  return users ? (id) => users.find((u) => u.id === id)?.fullName ?? t('unknownUser') : null;
}

/** The roles this user may offer: only an owner makes another owner. The server also refuses a role with more access than one's own. */
export function useGrantableRoles(enabled = true) {
  const isOwner = useSession((s) => s.me?.roles.includes(OWNER) ?? false);
  const query = useRoles(enabled);
  return { ...query, data: query.data?.filter((r) => isOwner || r.systemCode !== OWNER) };
}

/** The same rule as UserAccess.CheckManaged on the server, to hide what it would refuse. */
export function canManage(me: Me, user: User): boolean {
  if (user.id === me.userId) return false;
  if (!me.roles.includes(OWNER) && user.roles.some((r) => r.systemCode === OWNER)) return false;
  return me.allBranches || (!user.allBranches && user.branches.every((b) => me.branches.some((mine) => mine.id === b.branchId)));
}

const phoneNumber = z
  .string()
  .transform((v) => toWesternDigits(v).replace(/\s/g, ''))
  .refine((v) => v === '' || /^(\+[1-9]\d{7,14}|01[0125]\d{8})$/.test(v), 'IDENTITY.PHONE_INVALID');

export const profileFields = {
  fullName: z.string().trim().min(1, 'COMMON.REQUIRED').regex(/^[\p{L}\p{M} .'-]{2,100}$/u, 'IDENTITY.FULL_NAME_INVALID'),
  phoneNumber,
  preferredLanguage: z.enum(['ar', 'en']),
};

export const roleIds = z.array(z.string()).min(1, 'IDENTITY.ROLES_REQUIRED');

export const branchFields = { branchIds: z.array(z.string()), defaultBranchId: z.string() };

/** The first chosen branch is the default one until another is picked. */
export function toAssignments({ branchIds, defaultBranchId }: { branchIds: string[]; defaultBranchId: string }): BranchAssignment[] {
  const main = branchIds.includes(defaultBranchId) ? defaultBranchId : branchIds[0];
  return branchIds.map((branchId) => ({ branchId, isDefault: branchId === main }));
}
