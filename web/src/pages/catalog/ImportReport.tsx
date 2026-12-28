import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { apiFetchBlob } from '../../api/files';
import { formatNumber } from '../../lib/format';
import { saveFile } from '../../lib/saveFile';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { Facts } from '../../ui/Section';
import { useErrorText } from '../../ui/useErrorText';
import { IMPORTS, OUTCOMES, ownProblem, rowsKey, type ImportJob, type ImportRow, type Outcome, type RowProblem } from './medicineImport';

/** Beside the outcomes: rows with a note. */
const UNIT_PRICE = 'unitPriceStays';

const TONES = { Create: 'good', Update: 'warning', Unchanged: 'neutral', Error: 'danger' } as const;

/** What a preview or an import says about every row of the file. */
export function ImportReport({ job }: { job: ImportJob }) {
  const { t } = useTranslation('medicineImport');
  const errorText = useErrorText();
  const format = useFormatSettings();
  const [outcome, setOutcome] = useState<Outcome | typeof UNIT_PRICE | ''>(job.counts.error > 0 ? 'Error' : '');
  const [page, setPage] = useState(1);
  const [failure, setFailure] = useState<unknown>(null);
  const rows = useQuery({
    queryKey: [...rowsKey(job.id), outcome, page],
    queryFn: () => apiFetch<Page<ImportRow>>(withQuery(`${IMPORTS}/${job.id}/rows`, { ...(outcome === UNIT_PRICE ? { unitPriceStays: 'true' } : { outcome }), page, pageSize: 25 })),
    placeholderData: keepPreviousData,
  });
  const number = (value: number) => formatNumber(value, format);
  const count = (o: Outcome) => job.counts[o.toLowerCase() as Lowercase<Outcome>];
  const show = (value: typeof outcome) => {
    setOutcome(value);
    setPage(1);
  };
  const saved = !job.dryRun && job.status !== 'Failed';

  const problem = (e: RowProblem) => {
    const own = ownProblem(e);
    return (
      <li key={e.column}>
        {e.column && (
          <>
            <code dir="ltr">{e.column}</code>
            {': '}
          </>
        )}
        {own ? t(`problems.${own}`) : errorText(e.code)}
        {e.otherRow !== null && <> {t('otherRow', { row: number(e.otherRow) })}</>}
        {e.medicine !== null && <> {t('otherMedicine', { code: e.medicine })}</>}
        {e.value !== null && (
          <span className="block text-sm text-muted">
            {t('inTheFile')} <bdi>{e.value}</bdi>
          </span>
        )}
      </li>
    );
  };

  return (
    <div className="space-y-4">
      <Facts items={OUTCOMES.map((o) => ({ label: t(`${saved ? 'saved' : 'counts'}.${o}`), value: number(count(o)) }))} />
      {job.newReferenceData.length > 0 && (
        <details className="rounded-md border border-line bg-surface p-4">
          <summary className="cursor-pointer font-medium">{t(saved ? 'newNames.saved' : 'newNames.title', { total: number(job.newReferenceData.length) })}</summary>
          <p className="mt-2">{t('newNames.help')}</p>
          <ul className="mt-2 list-disc ps-6">
            {job.newReferenceData.map((n) => (
              <li key={`${n.kind} ${n.name}`}>
                {t(`newNames.${n.kind}`)} <bdi>{n.name}</bdi>
              </li>
            ))}
          </ul>
        </details>
      )}
      {job.unitPriceStays > 0 && (
        <Alert tone="warning">
          <p>{t('unitPrice.rows', { total: number(job.unitPriceStays) })}</p>
          <Button variant="secondary" className="mt-3 text-ink" onClick={() => show(UNIT_PRICE)}>
            {t('unitPrice.show')}
          </Button>
        </Alert>
      )}
      <div className="flex flex-wrap items-end justify-between gap-3">
        <SelectField
          label={t('rows.show')}
          value={outcome}
          onChange={(e) => show(e.target.value as typeof outcome)}
        >
          <option value="">{t('rows.all', { total: number(job.totalRows) })}</option>
          {OUTCOMES.map((o) => (
            <option key={o} value={o}>
              {t(`rows.${o}`, { total: number(count(o)) })}
            </option>
          ))}
          {job.unitPriceStays > 0 && <option value={UNIT_PRICE}>{t('unitPrice.filter', { total: number(job.unitPriceStays) })}</option>}
        </SelectField>
        <Button variant="secondary" onClick={() => void apiFetchBlob(`${IMPORTS}/${job.id}/report`).then((blob) => saveFile(blob, 'import-report.csv'), setFailure)}>
          {t('rows.download')}
        </Button>
      </div>
      <ErrorAlert error={failure} />
      <QueryView query={rows}>
        {(data) => (
          <>
            <DataTable
              caption={t('rows.title')}
              rows={data.items.map((r) => ({ ...r, id: String(r.row) }))}
              empty={t('rows.none')}
              columns={[
                { header: t('rows.row'), cell: (r) => number(r.row) },
                {
                  header: t('rows.medicine'),
                  cell: (r) => (
                    <>
                      {r.medicineId && r.name ? (
                        <Link to={`/catalog/medicines/${r.medicineId}`} className="text-accent underline">
                          <bdi>{r.name}</bdi>
                        </Link>
                      ) : (
                        <bdi>{r.name}</bdi>
                      )}
                      {r.code && (
                        <span className="block text-sm text-muted">
                          <bdi dir="ltr">{r.code}</bdi>
                        </span>
                      )}
                    </>
                  ),
                },
                { header: t('rows.outcome'), cell: (r) => <Badge tone={TONES[r.outcome]}>{t(`outcomes.${saved && r.outcome !== 'Error' ? 'saved' : 'planned'}.${r.outcome}`)}</Badge> },
                {
                  header: t('rows.details'),
                  cell: (r) =>
                    (r.errors.length > 0 || r.changes.length > 0) && (
                      <ul className="min-w-56 space-y-2">
                        {r.errors.map(problem)}
                        {r.changes.map((c) => (
                          <li key={c.column}>
                            <code dir="ltr">{c.column}</code>
                            {': '}
                            {c.from ? (
                              <>
                                {t('rows.from')} <bdi>{c.from}</bdi> {t('rows.to')} <bdi>{c.to ?? t('rows.nothing')}</bdi>
                              </>
                            ) : (
                              <bdi>{c.to}</bdi>
                            )}
                            {c.unitPriceStays && <span className="block text-sm text-warning">{t('unitPrice.stays', { price: c.unitPriceStays })}</span>}
                          </li>
                        ))}
                      </ul>
                    ),
                },
              ]}
            />
            <Pagination page={data} onPage={setPage} />
          </>
        )}
      </QueryView>
    </div>
  );
}
