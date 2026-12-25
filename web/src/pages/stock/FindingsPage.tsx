import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useSession } from '../../auth/session';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import type { Finding } from './stock';

/** The differences one check found, in the branches of the user (US-04-18). */
export function FindingsPage() {
  const { t } = useTranslation('stock');
  const { runId } = useParams() as { runId: string };
  const format = useFormatSettings();
  const pathOf = useEntityPath();
  const branches = useSession((s) => s.me!.branches);
  const findings = useQuery({ queryKey: ['org', 'reconciliation', 'findings', runId], queryFn: () => apiFetch<{ items: Finding[] }>(`/inventory/reconciliation-runs/${runId}/findings`), staleTime: 0 });
  const value = (f: Finding, text: string) => (f.checkCode === 'STATUS_DERIVATION' ? t(`states.${text}`) : formatNumber(Number(text), format));
  const batch = (f: Finding) => {
    const path = pathOf({ type: 'Batch', id: f.batchId }, f.branchId);
    const number = <bdi dir="ltr">{f.batchNumber}</bdi>;
    return path ? (
      <Link to={path} className="text-accent underline">
        {number}
      </Link>
    ) : (
      number
    );
  };
  return (
    <>
      <PageHeader title={t('findings.title')} description={t('findings.help')}>
        <ButtonLink to="/stock/reconciliation" variant="secondary">
          {t('findings.back')}
        </ButtonLink>
      </PageHeader>
      <QueryView query={findings}>
        {({ items }) => (
          <DataTable
            caption={t('findings.title')}
            rows={items}
            empty={t('findings.empty')}
            columns={[
              { header: t('batch'), cell: batch },
              ...(branches.length > 1 ? [{ header: t('findings.branch'), cell: (f: Finding) => <bdi>{branches.find((b) => b.id === f.branchId)?.name}</bdi> }] : []),
              { header: t('findings.check'), cell: (f) => t(`checks.${f.checkCode}`) },
              { header: t('findings.expected'), numeric: true, cell: (f) => value(f, f.expectedValue) },
              { header: t('findings.actual'), numeric: true, cell: (f) => value(f, f.actualValue) },
              { header: t('findings.since'), cell: (f) => <bdi>{formatDateTime(f.firstDetectedAt, format)}</bdi> },
              { header: t('findings.resolvedAt'), cell: (f) => (f.resolvedAt ? <bdi>{formatDateTime(f.resolvedAt, format)}</bdi> : t('findings.open')) },
            ]}
          />
        )}
      </QueryView>
    </>
  );
}
