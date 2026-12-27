import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useFieldArray, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { apiFetchWithEtag, ApiError, hasCode } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Versioned } from '../../lib/useRecord';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { Pagination } from '../../ui/DataTable';
import { SelectField, TextAreaField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { useErrorText } from '../../ui/useErrorText';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { showExpiry } from '../receipts/receipts';
import { BatchPicker } from './BatchPicker';
import { DiscardButton } from './DiscardButton';
import { documentBody, documentSchema, documentValues, newLine, withLines, type DocumentValues, type LineValues } from './documentForm';
import { batchName, documentsPage, documentsPath, KINDS, WRITE_OFF_TYPES, type Kind, type StockDocument } from './documents';
import { DocumentStatus } from './DocumentStatus';
import { LineRow } from './LineRow';
import { Shortages } from './Shortages';

interface Props {
  kind: Kind;
  branchId: string;
  /** Missing for a new document. */
  record?: Versioned<StockDocument>;
  onCreated: (record: Versioned<StockDocument>) => void;
  onSubmitted: () => unknown;
  /** Drops what was typed and opens the newest version. */
  onReload: () => unknown;
}

/** What sending the form is for: only saving, saving before the user is asked to confirm, or submitting after that. */
type Intent = 'save' | 'check' | 'submit';

/** An imported opening balance can have 5,000 lines; only this many are drawn at a time. */
const LINES_SHOWN = 50;

/** A draft of an opening balance, an adjustment or a write-off (US-04-09, US-04-11, US-04-13). */
export function DocumentEditor({ kind, branchId, record, onCreated, onSubmitted, onReload }: Props) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const names = useMedicineNames();
  const medicines = useMedicineChoices();
  const keyFor = useIdempotencyKey();
  const scan = useRef<HTMLInputElement>(null);
  const intent = useRef<Intent>('save');
  const isOpening = kind === 'openingBalances';
  const { maxLines } = KINDS[kind];

  /** The draft as the server has it: what is typed here is newer. */
  const [server, setServer] = useState(record);
  const etag = useRef(record?.etag ?? undefined);
  const unsaved = useRef(false);
  const [saved, setSaved] = useState(false);
  const [problem, setProblem] = useState<unknown>(null);
  const [asking, setAsking] = useState(false);
  /** The medicine whose batches are shown. */
  const [picking, setPicking] = useState<Choice | null>(null);
  const [page, setPage] = useState(1);
  const [initial] = useState(() => documentValues(kind, record?.data, (l) => [names(l.medicine).primary, l.medicine.strengthText].filter(Boolean).join(' · ')));
  const [schema] = useState(() => documentSchema(kind));
  const path = (id = server!.data.id) => `${documentsPath(branchId, kind)}/${id}`;

  const changed = () => {
    unsaved.current = true;
    setSaved(false);
  };

  const save = async (values: DocumentValues): Promise<StockDocument> => {
    // oxlint-disable-next-line react/immutability -- runs only when the form below is sent
    const sent = JSON.stringify(form.getValues());
    const next = await apiFetchWithEtag<StockDocument>(server ? path() : documentsPath(branchId, kind), { method: server ? 'PUT' : 'POST', body: documentBody(kind, values), ifMatch: etag.current });
    etag.current = next.etag ?? undefined;
    unsaved.current = JSON.stringify(form.getValues()) !== sent; // the user may go on typing meanwhile
    setServer(next);
    setSaved(!unsaved.current);
    if (!server) onCreated(next);
    return next.data;
  };

  const { field, errorOf, onSubmit, busy, form } = useApiForm(schema, initial, async (values) => {
    const wanted = intent.current;
    setProblem(null);
    let stored = server?.data;
    try {
      if (wanted === 'save' || unsaved.current || !stored) stored = await save(values);
      if (wanted === 'check') {
        // A change by somebody else is better found before the user confirms. The submission names the version too.
        const now = await apiFetchWithEtag<StockDocument>(path(stored.id));
        if (now.etag !== etag.current) throw new ApiError(412, 'COMMON.CONCURRENCY_CONFLICT', '');
        setAsking(true);
      } else if (wanted === 'submit') {
        await apiFetchWithEtag<StockDocument>(`${path(stored.id)}/${isOpening ? 'post' : 'submit'}`, { method: 'POST', ifMatch: etag.current, idempotencyKey: keyFor({ id: stored.id, etag: etag.current }) });
        unsaved.current = false;
        await onSubmitted();
      }
    } catch (refusal) {
      const error = withLines(refusal, values.lines);
      setSaved(false);
      setProblem(error);
      if (hasCode(error, 'INVENTORY.PACK_SIZE_CHANGED')) changed(); // saving again takes the new pack size
      // The server joins equal lines when it saves; then the positions in a refused posting are not those of the form.
      if (wanted === 'submit' && stored && stored.lineCount !== values.lines.length && Object.keys((refusal as ApiError).fieldErrors ?? {}).length > 0) return;
      throw error; // the form shows the errors of single fields
    }
  });
  const { fields, append, remove } = useFieldArray({ control: form.control, name: 'lines' });
  const type = useWatch({ control: form.control, name: 'type' });
  const lineErrors = form.formState.errors.lines;
  const wrongLines = fields.flatMap((_, i) => (lineErrors?.[i] ? [i] : []));
  const lastPage = Math.max(1, Math.ceil(fields.length / LINES_SHOWN));
  const first = (Math.min(page, lastPage) - 1) * LINES_SHOWN;

  // A wrong line of another page would stay unseen.
  const firstWrong = wrongLines[0];
  const { isSubmitting } = form.formState;
  useEffect(() => {
    if (!isSubmitting && firstWrong !== undefined) setPage(Math.floor(firstWrong / LINES_SHOWN) + 1);
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- only after sending, not while the user corrects the lines
  }, [isSubmitting]);

  const send = (wanted: Intent) => {
    intent.current = wanted;
    void onSubmit();
  };
  const add = (line: LineValues, focus: keyof LineValues) => {
    append(line, { focusName: `lines.${fields.length}.${focus}` });
    setPage(Math.floor(fields.length / LINES_SHOWN) + 1);
    setPicking(null);
    changed();
  };
  const addNewBatch = (medicine: Choice) => add(newLine({ medicineId: medicine.id, medicineName: medicine.label, action: 'Increase', reason: isOpening ? '' : 'FoundStock' }), 'batchNumber');
  const choose = (medicine: Choice | null) => {
    if (!medicine) return;
    if (!isOpening) return setPicking(medicine);
    const waiting = form.getValues('lines').findIndex((l) => l.medicineId === medicine.id && l.batchNumber.trim() === '');
    if (waiting < 0) return addNewBatch(medicine);
    setPage(Math.floor(waiting / LINES_SHOWN) + 1); // scanned twice
    form.setFocus(`lines.${waiting}.batchNumber`);
  };
  const removeLine = (index: number) => {
    remove(index);
    changed();
    scan.current?.focus();
  };
  const overwrite = async () => {
    try {
      etag.current = (await apiFetchWithEtag<StockDocument>(path())).etag ?? undefined;
      unsaved.current = true;
      send('save');
    } catch (error) {
      setProblem(error);
    }
  };

  /** Enter moves on instead of sending the form: a scanner presses it after every code. */
  const onKeyDown = (e: KeyboardEvent<HTMLFormElement>) => {
    if ((e.ctrlKey || e.metaKey) && e.code === 'KeyS') {
      e.preventDefault();
      if (!busy) send('save');
      return;
    }
    if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement)) return;
    const handled = e.defaultPrevented; // a list took it to pick a choice
    e.preventDefault();
    if (handled || e.target === scan.current) return;
    const inputs = [...(e.target.closest('[role=group]')?.querySelectorAll<HTMLElement>('input, select') ?? [])];
    (inputs[inputs.indexOf(e.target) + 1] ?? scan.current)?.focus();
  };

  const batchOf = (id: string) => {
    const line = form.getValues('lines').find((l) => l.batchId === id);
    return line ? [line.medicineName, line.batchName].filter(Boolean).join(' · ') : '';
  };
  const linesError = errorOf('lines');
  return (
    <>
      <PageHeader title={t(server ? `${kind}.edit` : `${kind}.new`)} description={server && <DocumentStatus status="Draft" />}>
        {server && <DiscardButton kind={kind} branchId={branchId} id={server.data.id} etag={() => etag.current} onReload={onReload} onDiscarded={() => (unsaved.current = false)} />}
      </PageHeader>
      <form onSubmit={onSubmit} onChange={changed} onKeyDown={onKeyDown} noValidate>
        {kind === 'writeOffs' && (
          <div className="mb-6 max-w-xs">
            <SelectField label={t('type')} {...field('type')}>
              {WRITE_OFF_TYPES.map((v) => (
                <option key={v} value={v}>
                  {t(`types.${v}`)}
                </option>
              ))}
            </SelectField>
          </div>
        )}
        <Section title={t('lines')}>
          <div className="mb-4 rounded-md border border-line bg-surface">
            {fields.length === 0 ? (
              <p className="p-6 text-center text-muted">{t('noLines')}</p>
            ) : (
              <ol start={first + 1}>
                {fields.slice(first, first + LINES_SHOWN).map((line, i) => (
                  <LineRow key={line.id} kind={kind} branchId={branchId} index={first + i} line={line} control={form.control} field={field} onRemove={() => removeLine(first + i)} />
                ))}
              </ol>
            )}
          </div>
          <Pagination page={{ items: [], page: Math.min(page, lastPage), pageSize: LINES_SHOWN, totalCount: fields.length }} onPage={setPage} />
          {fields.length < maxLines ? (
            // What is typed to search is no change of the document.
            <div className="mt-4 max-w-xl" onChange={(e) => e.stopPropagation()}>
              <Combobox ref={scan} label={t('scan')} hint={t(isOpening ? 'scanHintNew' : 'scanHint')} value={null} onChange={choose} {...medicines} />
              {picking && (
                <BatchPicker
                  key={picking.id}
                  branchId={branchId}
                  medicine={picking}
                  onlyExpired={kind === 'writeOffs' && type === 'Expired'}
                  taken={fields.map((l) => l.batchId)}
                  onPick={(b) =>
                    add(newLine({ medicineId: b.medicine.id, medicineName: picking.label, packSize: b.medicine.packSize, batchId: b.id, batchName: batchName(b), onHand: b.onHand }), kind === 'adjustments' ? 'action' : 'units')
                  }
                  onFound={kind === 'adjustments' ? () => addNewBatch(picking) : undefined}
                  onClose={() => {
                    setPicking(null);
                    scan.current?.focus();
                  }}
                />
              )}
            </div>
          ) : (
            <p className="mt-4 text-muted">{t('limit', { max: formatNumber(maxLines, format) })}</p>
          )}
        </Section>
        <div className="max-w-xl">
          <TextAreaField label={t('note')} dir="auto" maxLength={1000} {...field('note')} />
        </div>
        <div className="mt-6 space-y-4">
          {saved && <Alert>{t('messages.saved')}</Alert>}
          {linesError && <Alert tone="danger">{errorText(linesError)}</Alert>}
          {wrongLines.length > 0 && <Alert tone="danger">{t('wrongLines', { lines: wrongLines.map((i) => formatNumber(i + 1, format)).join(format.language === 'ar' ? '، ' : ', ') })}</Alert>}
          <Problem error={problem} nameOf={batchOf} onOverwrite={() => void overwrite()} onReload={onReload} />
          <div className="flex flex-wrap gap-3">
            <Button variant="secondary" busy={busy} onClick={() => send('save')}>
              {t('save')}
            </Button>
            <Button busy={busy} onClick={() => send('check')}>
              {t(`${kind}.submit`)}
            </Button>
            <ButtonLink to={documentsPage(branchId, kind)} variant="secondary">
              {t('close')}
            </ButtonLink>
          </div>
          <p className="text-sm text-muted">{t('keys')}</p>
        </div>
      </form>
      {asking && (
        <ConfirmDialog title={t(`${kind}.submit`)} confirmLabel={t(`${kind}.confirm`)} onClose={() => setAsking(false)} onConfirm={async () => send('submit')}>
          <p>{t('submitSummary', { lines: formatNumber(server?.data.lineCount ?? 0, format) })}</p>
          <p>{t(`${kind}.submitHelp`)}</p>
        </ConfirmDialog>
      )}
      <UnsavedWarning unsaved={unsaved} />
    </>
  );
}

/** Why a draft was not saved or submitted, and what can be done. Nothing that was typed is lost by any of these. */
function Problem({ error, nameOf, onOverwrite, onReload }: { error: unknown; nameOf: (batchId: string) => string; onOverwrite: () => void; onReload: () => unknown }) {
  const { t } = useTranslation('stockDocuments');
  if (error instanceof ApiError && error.status === 412) {
    return (
      <Alert tone="danger">
        <p>{t('conflict.text')}</p>
        <div className="mt-3 flex flex-wrap gap-3 text-ink">
          <Button variant="secondary" onClick={onOverwrite}>
            {t('conflict.overwrite')}
          </Button>
          <Button variant="secondary" onClick={() => void onReload()}>
            {t('conflict.reload')}
          </Button>
        </div>
      </Alert>
    );
  }
  const knownExpiry = hasCode(error, 'INVENTORY.BATCH_EXPIRY_MISMATCH') && (error.extensions.existingExpiryDate as string | undefined);
  return (
    <div className="space-y-3 empty:hidden">
      <ErrorAlert error={error} />
      <Shortages error={error} nameOf={nameOf} />
      {knownExpiry && (
        <p>
          {t('knownExpiry')} <bdi dir="ltr">{showExpiry(knownExpiry)}</bdi>
        </p>
      )}
      {(hasCode(error, 'INVENTORY.INVALID_STATE_TRANSITION') || hasCode(error, 'INVENTORY.OPENING_BALANCE_LOCKED')) && (
        <Button variant="secondary" onClick={() => void onReload()}>
          {t('common:reload')}
        </Button>
      )}
    </div>
  );
}
