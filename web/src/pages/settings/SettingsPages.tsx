import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { useCan } from '../../auth/session';
import { ORGANIZATION_SETTINGS, useOrganizationSettings, type Setting } from '../../lib/useFormatSettings';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { SettingsForm } from './SettingsForm';
import type { Definition } from './settings';

const useDefinitions = () => useQuery({ queryKey: ['org', 'setting-definitions'], queryFn: () => apiFetch<Definition[]>('/settings/definitions'), staleTime: Infinity });

/** Settings of the whole organization (US-10-18). */
export function OrganizationSettingsPage() {
  const { t } = useTranslation('settings');
  const queries = useQueryClient();
  const definitions = useDefinitions();
  const settings = useOrganizationSettings();
  const canEdit = useCan('settings.organization.manage');
  return (
    <>
      <PageHeader title={t('organizationTitle')} description={t('organizationHelp')} />
      <QueryView query={definitions}>
        {(list) => (
          <QueryView query={settings}>
            {(view) => (
              <SettingsForm
                settings={view}
                definitions={list}
                path="/settings/organization"
                level="Organization"
                canEdit={canEdit}
                onSaved={(saved) => queries.setQueryData(ORGANIZATION_SETTINGS, saved)}
                onReload={settings.refetch}
              />
            )}
          </QueryView>
        )}
      </QueryView>
    </>
  );
}

/** Settings of one branch, with what it inherits from the organization (US-10-19). */
export function BranchSettingsPage() {
  const { t } = useTranslation('settings');
  const { branchId } = useParams() as { branchId: string };
  const queries = useQueryClient();
  const path = `/branches/${branchId}/settings`;
  const queryKey = [['branch', branchId], 'settings'];
  const definitions = useDefinitions();
  // Always read again: a change for the organization also changes what the branch inherits.
  const settings = useQuery({ queryKey, queryFn: () => apiFetchWithEtag<{ items: Setting[] }>(path), staleTime: 0 });
  const canEdit = useCan('settings.branch.manage');
  return (
    <>
      <PageHeader title={t('branchTitle')} description={t('branchHelp')} />
      <QueryView query={definitions}>
        {(list) => (
          <QueryView query={settings}>
            {(view) => (
              <SettingsForm
                key={branchId}
                settings={{ ...view, data: { items: view.data.items.filter((i) => i.overridable) } }}
                definitions={list}
                path={path}
                level="Branch"
                canEdit={canEdit}
                onSaved={(saved) => queries.setQueryData(queryKey, saved)}
                onReload={settings.refetch}
                onRemove={async (key) => {
                  await apiFetch(`${path}/${key}`, { method: 'DELETE' });
                  return settings.refetch();
                }}
              />
            )}
          </QueryView>
        )}
      </QueryView>
    </>
  );
}
