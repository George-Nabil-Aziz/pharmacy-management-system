import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { apiUpload } from '../../api/files';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, FileButton } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { useErrorText } from '../../ui/useErrorText';
import { stockKey, stockPath } from './stock';

const COLUMNS = 'medicineCode,minQuantity,maxQuantity';

interface RowError {
  /** As the spreadsheet counts. */
  row: number;
  column: string;
  code: string;
}

/** Sets the levels of many medicines from a file; one wrong row refuses all of it (FR-04-045). */
export function ReorderImportDialog({ branchId, onClose }: { branchId: string; onClose: () => void }) {
  const { t } = useTranslation('stock');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const queries = useQueryClient();
  const upload = useMutation({
    mutationFn: (file: File) => apiUpload<{ imported: number }>(`${stockPath(branchId)}/reorder-settings/import`, file, () => undefined),
    onSuccess: () => queries.invalidateQueries({ queryKey: stockKey(branchId) }),
  });
  const { rowErrors = [], totalErrorCount = 0 } = (upload.error instanceof ApiError ? upload.error.extensions : {}) as { rowErrors?: RowError[]; totalErrorCount?: number };
  return (
    <Dialog title={t('import.title')} onClose={onClose} wide>
      <div className="space-y-4">
        <p>{t('import.help')}</p>
        <p>
          <code dir="ltr">{COLUMNS}</code>
        </p>
        <FileButton accept=".csv,text/csv" disabled={upload.isPending} onFile={(file) => upload.mutate(file)}>
          {t('import.choose')}
        </FileButton>
        {upload.isPending && <p role="status">{t('common:loading')}</p>}
        <ErrorAlert error={upload.error} />
        {upload.data && <Alert>{t('import.done', { count: formatNumber(upload.data.imported, format) })}</Alert>}
        {rowErrors.length > 0 && (
          <>
            {totalErrorCount > rowErrors.length && <p>{t('import.first', { shown: formatNumber(rowErrors.length, format), total: formatNumber(totalErrorCount, format) })}</p>}
            <DataTable
              caption={t('import.errors')}
              empty=""
              rows={rowErrors.map((e, i) => ({ ...e, id: String(i) }))}
              columns={[
                { header: t('import.row'), cell: (e) => formatNumber(e.row, format) },
                { header: t('import.column'), cell: (e) => <bdi dir="ltr">{e.column}</bdi> },
                { header: t('import.problem'), cell: (e) => errorText(e.code) },
              ]}
            />
          </>
        )}
      </div>
      <DialogActions>
        <Button variant="secondary" onClick={onClose}>
          {t('common:close')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
