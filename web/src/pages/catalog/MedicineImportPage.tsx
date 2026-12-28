import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch, hasCode } from '../../api/client';
import { apiFetchBlob, apiUpload } from '../../api/files';
import { useCan, useSession } from '../../auth/session';
import { formatNumber } from '../../lib/format';
import { saveFile } from '../../lib/saveFile';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink, FileButton } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { CheckboxField, SelectField } from '../../ui/Field';
import { FileColumns, UploadStatus } from '../../ui/ImportFile';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { CATALOG } from './catalog';
import { FILE_REASONS, MEDICINE_COLUMNS, IMPORTS, MAX_FILE_BYTES, type ImportJob, type ImportOptions } from './medicineImport';
import { ImportReport } from './ImportReport';

interface Preview {
  job: ImportJob;
  key: string;
  file: File;
  options: ImportOptions;
}

const CONFIRMATIONS = ['createMissingReferenceData', 'confirmDuplicates', 'confirmLargePriceChanges'] as const;

/** Medicines from a spreadsheet: first a preview that changes nothing, then the import (US-03-14, US-03-15). */
export function MedicineImportPage() {
  const { t } = useTranslation('medicineImport');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const branch = useSession((s) => s.me!.branches[0]);
  const canEnterStock = useCan('inventory.opening-balances.manage');
  const [options, setOptions] = useState<ImportOptions>({ matchBy: 'Barcode', createMissingReferenceData: false, confirmLargePriceChanges: false, confirmDuplicates: false });
  const [file, setFile] = useState<File | null>(null);
  /** What the preview showed is what the import sends. `key` belongs to that import, so pressing the button twice never imports twice. */
  const [preview, setPreview] = useState<Preview | null>(null);
  const [done, setDone] = useState<ImportJob | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const [work, setWork] = useState<{ sent: number; importing: boolean } | null>(null);
  const [confirming, setConfirming] = useState(false);
  const number = (value: number) => formatNumber(value, format);

  const send = (chosen: File, choice: ImportOptions, importing: boolean, key: string, mode = 'AllOrNothing') =>
    apiUpload<ImportJob>(IMPORTS, chosen, (sent) => setWork({ sent, importing }), {
      idempotencyKey: key,
      fields: { ...Object.fromEntries(Object.entries(choice).map(([name, value]) => [name, String(value)])), dryRun: String(!importing), mode },
    });

  const show = async (chosen: File, choice: ImportOptions) => {
    setPreview(null);
    setDone(null);
    setFailure(null);
    setWork({ sent: 0, importing: false });
    try {
      if (chosen.size > MAX_FILE_BYTES) throw new ApiError(413, 'CATALOG.IMPORT_FILE_TOO_LARGE', '');
      setPreview({ job: await send(chosen, choice, false, crypto.randomUUID()), key: crypto.randomUUID(), file: chosen, options: choice });
    } catch (error) {
      setFailure(error);
    } finally {
      setWork(null);
    }
  };

  const choose = async (picked: File) => {
    setWork({ sent: 0, importing: false }); // no other choice while the file is read
    // A copy, so that the import sends exactly what the preview showed, also when the file was saved again in the meantime.
    const copy = await picked.arrayBuffer().then((bytes) => new File([bytes], picked.name, { type: 'text/csv' }), () => picked);
    setFile(copy);
    await show(copy, options);
  };

  const change = (next: Partial<ImportOptions>) => {
    const choice = { ...options, ...next };
    setOptions(choice);
    if (file && !done) void show(file, choice);
  };

  const runImport = async ({ job, key, file: chosen, options: choice }: Preview) => {
    setWork({ sent: 0, importing: true });
    setFailure(null);
    try {
      const result = await send(chosen, choice, true, key, job.counts.error > 0 ? 'SkipInvalid' : 'AllOrNothing');
      setDone(result);
      setPreview(null);
      void queries.invalidateQueries({ queryKey: CATALOG });
    } catch (error) {
      setFailure(error); // also on the page, because the dialog may be closed by now
      if (!hasCode(error, 'CATALOG.IMPORT_HAS_ERRORS')) throw error;
      // Something changed since the preview: the new report says what, and it needs a new decision.
      setPreview({ job: await apiFetch<ImportJob>(`${IMPORTS}/${String(error.extensions.jobId)}`), key: crypto.randomUUID(), file: chosen, options: choice });
    } finally {
      setWork(null);
    }
  };

  const reason = hasCode(failure, 'CATALOG.IMPORT_FILE_INVALID') ? FILE_REASONS.find((r) => r === failure.extensions.reason) : undefined;
  const counts = preview?.job.counts;
  const changing = counts ? counts.create + counts.update : 0;
  return (
    <>
      <PageHeader title={t('title')} description={t('help')}>
        <ButtonLink to="/catalog/medicines" variant="secondary">
          {t('close')}
        </ButtonLink>
      </PageHeader>

      {done && (
        <div className="mb-8 space-y-4">
          <Alert>{t('done', { create: number(done.counts.create), update: number(done.counts.update), unchanged: number(done.counts.unchanged) })}</Alert>
          {done.counts.error > 0 && <Alert tone="warning">{t('leftOut', { total: number(done.counts.error) })}</Alert>}
          <div className="flex flex-wrap gap-3">
            <ButtonLink to="/catalog/medicines">{t('showMedicines')}</ButtonLink>
            {canEnterStock && branch && (
              <ButtonLink to={`/b/${branch.id}/inventory/opening-balances`} variant="secondary">
                {t('nextStock')}
              </ButtonLink>
            )}
          </div>
        </div>
      )}

      <Section title={t('file.title')}>
        <ol className="mb-4 list-decimal space-y-1 ps-6">
          <li>{t('steps.template')}</li>
          <li>{t('steps.fill')}</li>
          <li>{t('steps.save')}</li>
          <li>{t('steps.choose')}</li>
        </ol>
        <div className="mb-6 flex flex-wrap gap-3">
          <Button variant="secondary" onClick={() => void apiFetchBlob(`${IMPORTS}/template`).then((blob) => saveFile(blob, 'medicines.csv'), setFailure)}>
            {t('file.template')}
          </Button>
          <FileButton accept=".csv,text/csv" disabled={work !== null} onFile={(picked) => void choose(picked)}>
            {t(file ? 'file.chooseAgain' : 'file.choose')}
          </FileButton>
        </div>
        <fieldset disabled={work !== null} className="max-w-2xl space-y-3">
          <legend className="mb-2 font-medium">{t('options.title')}</legend>
          <SelectField label={t('options.matchBy')} hint={t('options.matchByHint')} value={options.matchBy} onChange={(e) => change({ matchBy: e.target.value as ImportOptions['matchBy'] })}>
            <option value="Barcode">{t('options.barcode')}</option>
            <option value="Code">{t('options.code')}</option>
          </SelectField>
          {CONFIRMATIONS.map((name) => (
            <CheckboxField key={name} label={t(`options.${name}`)} checked={options[name]} onChange={(e) => change({ [name]: e.target.checked })} />
          ))}
        </fieldset>
      </Section>

      {(work !== null || failure !== null) && (
        <div className="mb-8 space-y-3">
          {file && (
            <p>
              {t('file.name')} <bdi>{file.name}</bdi>
            </p>
          )}
          {work && !confirming && <UploadStatus sent={work.sent} sending={t('sending')} working={t(work.importing ? 'importing' : 'checking')} />}
          <ErrorAlert error={failure} />
          {reason && <p>{t(`reasons.${reason}`, { column: String((failure as ApiError).extensions.column ?? '') })}</p>}
        </div>
      )}

      {preview && counts && (
        <Section title={t('preview.title')}>
          <p className="mb-4">{t('preview.nothingYet')}</p>
          <ImportReport key={preview.job.id} job={preview.job} />
          {counts.error > 0 && <p className="mt-4">{t('preview.correct')}</p>}
          {changing === 0 && counts.error === 0 && <p className="mt-4">{t('preview.nothingToDo')}</p>}
          {changing > 0 && (
            <Button className="mt-4" variant={counts.error > 0 ? 'secondary' : 'primary'} disabled={work !== null} onClick={() => setConfirming(true)}>
              {t(counts.error > 0 ? 'import.withoutErrors' : 'import.all', { total: number(changing), errors: number(counts.error) })}
            </Button>
          )}
        </Section>
      )}
      {done && (
        <Section title={t('report.title')}>
          <ImportReport job={done} />
        </Section>
      )}

      <Section title={t('columns.title')}>
        <p className="mb-3">{t('columns.rules')}</p>
        <ul className="mb-3 list-disc space-y-1 ps-6">
          <li>{t('columns.excel')}</li>
          <li>{t('columns.decimals')}</li>
          <li>{t('columns.empty')}</li>
        </ul>
        <FileColumns
          caption={t('columns.title')}
          headers={[t('columns.column'), t('columns.needed'), t('columns.meaning')]}
          columns={Object.entries(MEDICINE_COLUMNS).map(([id, required]) => ({ id, required, meaning: t(`columns.meanings.${id}`) }))}
        />
      </Section>

      {confirming && preview && counts && (
        <ConfirmDialog
          title={t('import.title')}
          confirmLabel={t('import.confirm')}
          onConfirm={() => runImport(preview)}
          onClose={() => setConfirming(false)}
        >
          <p>{t('import.question', { create: number(counts.create), update: number(counts.update) })}</p>
          {counts.error > 0 && <p>{t('import.skipped', { total: number(counts.error) })}</p>}
          <p className="text-sm text-muted">{t('import.safe')}</p>
          {work && <UploadStatus sent={work.sent} sending={t('sending')} working={t('importing')} />}
        </ConfirmDialog>
      )}
    </>
  );
}
