import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch } from '../../api/client';
import { useSession } from '../../auth/session';
import { formatDateTime } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { QueryView } from '../../ui/QueryView';
import { Facts } from '../../ui/Section';
import { useAuditNames, type AuditDetail } from './audit';

interface Props {
  id: string;
  onClose: () => void;
  /** Shows everything that happened to the same record. */
  onRecord: (entityType: string, entityId: string) => void;
}

/** One audit entry with the changed fields before and after. */
export function AuditEntryDialog({ id, onClose, onRecord }: Props) {
  const { t } = useTranslation('audit');
  const names = useAuditNames();
  const format = useFormatSettings();
  const entityPath = useEntityPath();
  const branches = useSession((s) => s.me!.branches);
  const detail = useQuery({ queryKey: ['org', 'audit', 'detail', id], queryFn: () => apiFetch<AuditDetail>(`/audit/logs/${id}`) });
  return (
    <Dialog title={t('entry')} onClose={onClose} wide>
      <QueryView query={detail}>
        {({ entry, changes, ipAddress, userAgent, sealStatus, chainSequence }) => {
          const page = entityPath({ type: entry.entityType, id: entry.entityId }, entry.branchId);
          return (
            <div className="space-y-6">
              <Facts
                items={[
                  { label: t('event'), value: names.event(entry.eventCode) },
                  { label: t('time'), value: <bdi>{formatDateTime(entry.occurredAt, format)}</bdi> },
                  { label: t('actor'), value: <bdi>{names.actor(entry)}</bdi> },
                  { label: t('record'), value: page ? <Link to={page} className="text-accent underline">{names.entity(entry.entityType)}</Link> : names.entity(entry.entityType) },
                  { label: t('branch'), value: <bdi>{entry.branchId ? (branches.find((b) => b.id === entry.branchId)?.name ?? entry.branchId) : t('wholeOrganization')}</bdi> },
                  ...(ipAddress ? [{ label: t('ipAddress'), value: <Identifier value={ipAddress} /> }] : []),
                  ...(userAgent ? [{ label: t('userAgent'), value: <Identifier value={userAgent} /> }] : []),
                  { label: t('seal'), value: t(`seals.${sealStatus}`, { sequence: chainSequence }) },
                  { label: t('correlation'), value: <Identifier value={entry.correlationId} /> },
                  { label: t('recordId'), value: <Identifier value={entry.entityId} /> },
                ]}
              />
              <DataTable
                caption={t('changes')}
                empty={t('noChanges')}
                rows={Object.entries(changes).map(([name, change]) => ({ id: name, ...change }))}
                columns={[
                  { header: t('field'), cell: (c) => names.field(c.id) },
                  { header: t('before'), cell: (c) => <Value value={c.before} /> },
                  { header: t('after'), cell: (c) => <Value value={c.after} /> },
                ]}
              />
              <Button variant="quiet" onClick={() => onRecord(entry.entityType, entry.entityId)}>
                {t('recordHistory')}
              </Button>
            </div>
          );
        }}
      </QueryView>
      <DialogActions>
        <Button variant="secondary" onClick={onClose}>
          {t('common:close')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}

function Identifier({ value }: { value: string }) {
  return (
    <bdi dir="ltr" className="text-sm break-all">
      {value}
    </bdi>
  );
}

function Value({ value }: { value: unknown }) {
  const { t } = useTranslation();
  if (value === null || value === undefined || value === '') return <span className="text-muted">{t('none')}</span>;
  if (typeof value === 'boolean') return t(value ? 'yes' : 'no');
  if (Array.isArray(value) && value.every((v) => typeof v !== 'object')) return <bdi>{value.join(', ')}</bdi>;
  if (typeof value === 'object') {
    return (
      <code dir="ltr" className="text-sm break-all whitespace-pre-wrap">
        {JSON.stringify(value, null, 1)}
      </code>
    );
  }
  return (
    <bdi dir="auto" className="break-words">
      {String(value)}
    </bdi>
  );
}
