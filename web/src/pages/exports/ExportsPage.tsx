import { useTranslation } from 'react-i18next';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable, type Column } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useDownload, useExports, type FileExport } from './exports';

const TONES = { Queued: 'neutral', Running: 'neutral', Completed: 'good', Failed: 'danger', Expired: 'neutral' } as const;

/** The files the user asked for: what became of them, and the download of those that are ready (US-09-19). */
export function ExportsPage() {
  const { t } = useTranslation(['exports', 'errors']);
  const format = useFormatSettings();
  const list = useExports();
  const download = useDownload();
  const time = (value: string | null) => value && <bdi>{formatDateTime(value, format)}</bdi>;
  const columns: Column<FileExport>[] = [
    {
      header: t('kind'),
      cell: (e) => (
        <>
          {t(`kinds.${e.kind}`)}
          {e.fileName && (
            <bdi dir="ltr" className="block text-sm text-muted">
              {e.fileName}
            </bdi>
          )}
        </>
      ),
    },
    { header: t('requestedAt'), cell: (e) => time(e.requestedAt) },
    {
      header: t('status'),
      cell: (e) => (
        <>
          <Badge tone={TONES[e.status]}>{t(`statuses.${e.status}`)}</Badge>
          {e.failureCode && <p className="mt-1">{t(e.failureCode, { ns: 'errors', keySeparator: false })}</p>}
        </>
      ),
    },
    { header: t('rows'), numeric: true, cell: (e) => e.rowCount !== null && formatNumber(e.rowCount, format) },
    { header: t('expiresAt'), cell: (e) => e.status === 'Completed' && time(e.expiresAt) },
    {
      header: t('download'),
      cell: (e) =>
        e.status === 'Completed' && (
          <Button variant="secondary" busy={download.isPending && download.variables.id === e.id} aria-label={t('downloadOf', { name: e.fileName })} onClick={() => download.mutate(e)}>
            {t('download')}
          </Button>
        ),
    },
  ];
  return (
    <>
      <PageHeader title={t('title')} description={t('help')} />
      <div className="mb-4 empty:hidden">
        <ErrorAlert error={download.error} />
      </div>
      <QueryView query={list}>{(files) => <DataTable caption={t('title')} rows={files.items} empty={t('empty')} columns={columns} />}</QueryView>
    </>
  );
}
