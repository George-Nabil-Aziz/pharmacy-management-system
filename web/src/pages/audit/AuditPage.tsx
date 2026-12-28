import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { dayIn, formatDateTime } from '../../lib/format';
import { useCursorList } from '../../lib/useCursorList';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { ExportStarted } from '../exports/ExportStarted';
import { useUserList } from '../users/users';
import { AuditEntryDialog } from './AuditEntryDialog';
import { useAuditNames, type AuditEntry } from './audit';
import { ExportDialog } from './ExportDialog';

const CATEGORIES = ['Security', 'Configuration', 'Financial', 'Medical'];

/** Search in the audit log (US-10-04). The last 7 days are shown until other dates are chosen. */
export function AuditPage() {
  const { t } = useTranslation('audit');
  const names = useAuditNames();
  const format = useFormatSettings();
  const branches = useSession((s) => s.me!.branches);
  const users = useUserList();
  const mayVerify = useCan('audit.chain.verify');
  const mayExport = useCan('audit.logs.export');
  const [exporting, setExporting] = useState(false);
  const [exported, setExported] = useState(false);
  const [opened, setOpened] = useState<string | null>(null);
  const { get, set } = useUrlFilters();
  const filters = {
    from: get('from') || dayIn(format.timeZone, -6),
    to: get('to') || dayIn(format.timeZone),
    category: get('category'),
    eventCodes: get('eventCodes'),
    outcome: get('outcome'),
    actorType: get('actorType'),
    actorUserId: get('actorUserId'),
    branchId: get('branchId'),
    entityType: get('entityType'),
    entityId: get('entityId'),
  };
  const events = useQuery({ queryKey: ['org', 'audit-events'], queryFn: () => apiFetch<{ code: string; category: string }[]>('/audit/event-types'), staleTime: Infinity });
  const entries = useCursorList<AuditEntry>(['org', 'audit'], '/audit/logs', filters);
  const categories = CATEGORIES.filter((c) => !filters.category || c === filters.category);

  return (
    <>
      <PageHeader title={t('title')} description={t('help')}>
        <ButtonLink to="/audit/activity" variant="secondary">
          {t('activity.title')}
        </ButtonLink>
        {mayVerify && (
          <ButtonLink to="/audit/chain" variant="secondary">
            {t('chain.title')}
          </ButtonLink>
        )}
        {mayExport && (
          <Button variant="secondary" onClick={() => setExporting(true)}>
            {t('export.title')}
          </Button>
        )}
      </PageHeader>
      <div className="mb-4 empty:hidden">{exported && <ExportStarted />}</div>
      <div role="search" className="mb-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <TextField label={t('from')} type="date" value={filters.from} max={filters.to} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" value={filters.to} min={filters.from} onChange={(e) => set({ to: e.target.value })} />
        <SelectField label={t('category')} value={filters.category} onChange={(e) => set({ category: e.target.value, eventCodes: '' })}>
          <option value="">{t('common:all')}</option>
          {CATEGORIES.map((c) => (
            <option key={c} value={c}>
              {t(`categories.${c}`)}
            </option>
          ))}
        </SelectField>
        <SelectField label={t('event')} value={filters.eventCodes} onChange={(e) => set({ eventCodes: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {categories.map((c) => (
            <optgroup key={c} label={t(`categories.${c}`)}>
              {events.data
                ?.filter((e) => e.category === c)
                .map((e) => (
                  <option key={e.code} value={e.code}>
                    {names.event(e.code)}
                  </option>
                ))}
            </optgroup>
          ))}
        </SelectField>
        <SelectField label={t('outcome')} value={filters.outcome} onChange={(e) => set({ outcome: e.target.value })}>
          <option value="">{t('common:all')}</option>
          <option value="Succeeded">{t('outcomes.Succeeded')}</option>
          <option value="Failed">{t('outcomes.Failed')}</option>
        </SelectField>
        <SelectField label={t('actorType')} value={filters.actorType} onChange={(e) => set({ actorType: e.target.value })}>
          <option value="">{t('common:all')}</option>
          <option value="User">{t('users')}</option>
          <option value="System">{t('system')}</option>
        </SelectField>
        {users && (
          <SelectField label={t('actor')} value={filters.actorUserId} onChange={(e) => set({ actorUserId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {users.map((u) => (
              <option key={u.id} value={u.id}>
                {u.fullName}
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
      {filters.entityId && (
        <p className="mb-4 flex flex-wrap items-center gap-3">
          <span>{t('oneRecord', { type: names.entity(filters.entityType) })}</span>
          <Button variant="secondary" onClick={() => set({ entityType: '', entityId: '' })}>
            {t('allRecords')}
          </Button>
        </p>
      )}
      <QueryView query={entries}>
        {(rows) => (
          <DataTable
            caption={t('title')}
            rows={rows}
            empty={t('empty')}
            columns={[
              { header: t('time'), cell: (e) => <bdi>{formatDateTime(e.occurredAt, format)}</bdi> },
              {
                header: t('event'),
                cell: (e) => (
                  <button type="button" onClick={() => setOpened(e.id)} className="text-start text-accent underline">
                    {names.event(e.eventCode)}
                  </button>
                ),
              },
              { header: t('actor'), cell: (e) => <bdi>{names.actor(e)}</bdi> },
              { header: t('record'), cell: (e) => names.entity(e.entityType) },
              { header: t('outcome'), cell: (e) => <Badge tone={e.outcome === 'Failed' ? 'warning' : 'neutral'}>{t(`outcomes.${e.outcome}`)}</Badge> },
            ]}
          />
        )}
      </QueryView>
      <LoadMore query={entries} />
      {exporting && <ExportDialog filter={filters} onStarted={() => setExported(true)} onClose={() => setExporting(false)} />}
      {opened && (
        <AuditEntryDialog
          id={opened}
          onClose={() => setOpened(null)}
          onRecord={(entityType, entityId) => {
            setOpened(null);
            set({ entityType, entityId, from: dayIn(format.timeZone, -365), to: '', category: '', eventCodes: '', outcome: '', actorType: '', actorUserId: '' });
          }}
        />
      )}
    </>
  );
}
