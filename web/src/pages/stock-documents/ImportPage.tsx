import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { hasCode } from '../../api/client';
import { apiUpload } from '../../api/files';
import { formatNumber } from '../../lib/format';
import { saveFile } from '../../lib/saveFile';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink, FileButton } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { useErrorText } from '../../ui/useErrorText';
import { documentsPage, documentsPath, useOpeningLock, type StockDocument } from './documents';
import { COLUMNS } from './importColumns';
import { ClosedNotice } from './OpeningLockSection';

const REQUIRED = 5;

/** Reasons that mean something else in a file than on a form. */
const OWN_TEXTS: Record<string, string> = { 'COMMON.NOT_FOUND': 'noMedicine', 'COMMON.INVALID_ENUM': 'unit', 'INVENTORY.SELLING_PRICE_INVALID': 'price', 'INVENTORY.UNIT_COST_INVALID': 'cost' };

interface RowError {
  row: number;
  /** Empty when the whole row is wrong. */
  column: string;
  code: string;
}

export interface ImportSummary {
  rowsRead: number;
  linesCreated: number;
  merged: number;
}

/** Turns a spreadsheet of shelf stock into a draft opening balance; one wrong row refuses the whole file (US-04-10). */
export function ImportPage() {
  const { t } = useTranslation('stockDocuments');
  const errorText = useErrorText();
  const format = useFormatSettings();
  const navigate = useNavigate();
  const { branchId } = useParams() as { branchId: string };
  const lock = useOpeningLock(branchId);
  const [fileName, setFileName] = useState('');
  const [sent, setSent] = useState<number | null>(null);
  const [failure, setFailure] = useState<unknown>(null);

  const upload = async (file: File) => {
    setFileName(file.name);
    setFailure(null);
    setSent(0);
    try {
      const { document, ...summary } = await apiUpload<ImportSummary & { document: StockDocument }>(`${documentsPath(branchId, 'openingBalances')}/import`, file, setSent);
      await navigate(`${documentsPage(branchId, 'openingBalances')}/${document.id}`, { state: { message: 'imported', summary } });
    } catch (error) {
      setFailure(error);
      setSent(null);
    }
  };
  const rowErrors = hasCode(failure, 'INVENTORY.IMPORT_VALIDATION_FAILED') ? (failure.extensions.rowErrors as RowError[]).map((e, i) => ({ ...e, id: String(i) })) : [];
  const total = rowErrors.length > 0 && hasCode(failure, 'INVENTORY.IMPORT_VALIDATION_FAILED') ? (failure.extensions.totalErrorCount as number) : 0;
  const reason = hasCode(failure, 'INVENTORY.IMPORT_FILE_INVALID') && (failure.extensions.reason as string | undefined);
  const busy = sent !== null;
  return (
    <>
      <PageHeader title={t('import.title')} description={t('import.help')}>
        <ButtonLink to={documentsPage(branchId, 'openingBalances')} variant="secondary">
          {t('close')}
        </ButtonLink>
      </PageHeader>
      <QueryView query={lock}>
        {(state) =>
          state.locked ? (
            <ClosedNotice lock={state} />
          ) : (
            <>
              <div className="mb-8 space-y-4">
                <div className="flex flex-wrap gap-3">
                  <FileButton accept=".csv,text/csv" disabled={busy} onFile={(file) => void upload(file)}>
                    {t('import.choose')}
                  </FileButton>
                  {/* The mark at the start makes Excel read the file as UTF-8. */}
                  <Button variant="secondary" onClick={() => saveFile(new Blob([`\uFEFF${COLUMNS.join(',')}\r\n`], { type: 'text/csv' }), 'opening-balance.csv')}>
                    {t('import.template')}
                  </Button>
                </div>
                {busy && (
                  <div role="status">
                    {t(sent < 1 ? 'import.sending' : 'import.checking')}
                    <progress aria-label={t('import.sending')} max={1} value={sent} className="ms-3 align-middle accent-accent" />
                  </div>
                )}
                {failure !== null && (
                  <div className="space-y-3">
                    <p>
                      {t('import.file')} <bdi>{fileName}</bdi>
                    </p>
                    <ErrorAlert error={failure} />
                    {reason && (
                      <p className="text-sm">
                        {t('import.serverSays')} <bdi dir="ltr">{reason}</bdi>
                      </p>
                    )}
                  </div>
                )}
              </div>
              {rowErrors.length > 0 && (
                <Section title={t('import.errors')}>
                  <p className="mb-3">{t(total > rowErrors.length ? 'import.firstErrors' : 'import.errorCount', { shown: formatNumber(rowErrors.length, format), total: formatNumber(total, format) })}</p>
                  <DataTable
                    caption={t('import.errors')}
                    rows={rowErrors}
                    empty=""
                    columns={[
                      { header: t('import.row'), cell: (e) => formatNumber(e.row, format) },
                      { header: t('import.column'), cell: (e) => (e.column ? <bdi dir="ltr">{e.column}</bdi> : t('import.wholeRow')) },
                      { header: t('import.problem'), cell: (e) => (OWN_TEXTS[e.code] ? t(`import.problems.${OWN_TEXTS[e.code]}`) : errorText(e.code)) },
                    ]}
                  />
                </Section>
              )}
              <Section title={t('import.columns')}>
                <p className="mb-3">{t('import.rules')}</p>
                <DataTable
                  caption={t('import.columns')}
                  rows={COLUMNS.map((id, i) => ({ id, required: i < REQUIRED }))}
                  empty=""
                  columns={[
                    { header: t('import.column'), cell: (c) => <code dir="ltr">{c.id}</code> },
                    { header: t('import.needed'), cell: (c) => t(c.required ? 'common:yes' : 'common:no') },
                    { header: t('import.meaning'), cell: (c) => <span className="block min-w-48">{t(`import.meanings.${c.id}`)}</span> },
                  ]}
                />
              </Section>
            </>
          )
        }
      </QueryView>
    </>
  );
}
