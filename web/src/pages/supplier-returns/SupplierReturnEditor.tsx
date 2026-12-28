import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Controller, useFieldArray } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { ApiError, apiFetch, apiFetchWithEtag, hasCode, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatMoney, formatNumber } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Versioned } from '../../lib/useRecord';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { SelectField, TextAreaField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { useErrorText } from '../../ui/useErrorText';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { PostReturnDialog } from './PostReturnDialog';
import { ReturnLineRow } from './ReturnLineRow';
import { hasControlled, MAX_LINES, newLine, REASONS, returnBody, returnSchema, returnsKey, returnsPage, returnsPath, returnValues, withExpiring, type EligibleBatch, type ReturnLine, type ReturnMedicine, type ReturnValues, type SupplierReturn } from './supplierReturns';
import { SupplierReturnStatus } from './SupplierReturnStatus';

interface Props {
  branchId: string;
  /** Missing for a new return. */
  record?: Versioned<SupplierReturn>;
  onCreated: (record: Versioned<SupplierReturn>) => void;
  onPosted: (record: Versioned<SupplierReturn>) => void;
  /** Drops what was typed and opens the newest version. */
  onReload: () => unknown;
}

const SERVER_NAMES = { supplierId: 'supplier' };

/** A draft return (US-05-16). Saving it holds the stock, so that nobody sells it before the supplier takes it. */
export function SupplierReturnEditor({ branchId, record, onCreated, onPosted, onReload }: Props) {
  const { t } = useTranslation('supplierReturns');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const names = useMedicineNames();
  const medicines = useMedicineChoices(true);
  const canPost = useCan('procurement.supplier-returns.post');
  const canChoose = useCan('inventory.batches.override-fefo');
  const keyFor = useIdempotencyKey();
  const scan = useRef<HTMLInputElement>(null);
  /** What the form is sent for: only saving, or posting after it. */
  const wanted = useRef<'save' | 'post'>('save');

  /** The draft as the server has it: what is typed here is newer. */
  const [server, setServer] = useState(record);
  const etag = useRef(record?.etag ?? undefined);
  const unsaved = useRef(false);
  const [hasChanges, setHasChanges] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [problem, setProblem] = useState<unknown>(null);
  const [posting, setPosting] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [searching, setSearching] = useState(false);

  const nameOf = (m: ReturnMedicine) => [names(m).primary, m.strengthText].filter(Boolean).join(' · ');
  const [initial] = useState(() => returnValues(record?.data, format.language, (l: ReturnLine) => nameOf(l.medicine)));
  const path = (id = server!.data.id) => `${returnsPath(branchId)}/${id}`;

  const changed = (now = true) => {
    unsaved.current = now;
    setHasChanges(now);
    if (now) setMessage(null);
  };

  const save = async (values: ReturnValues) => {
    // oxlint-disable-next-line react/immutability -- runs only when the form below is sent
    const sent = JSON.stringify(form.getValues());
    const body = returnBody(values);
    const next = await apiFetchWithEtag<SupplierReturn>(server ? path() : returnsPath(branchId), {
      method: server ? 'PUT' : 'POST', body, ifMatch: etag.current, idempotencyKey: server ? undefined : keyFor(body),
    });
    etag.current = next.etag ?? undefined;
    changed(JSON.stringify(form.getValues()) !== sent); // the user may have gone on typing
    setServer(next);
    setMessage(t('messages.saved'));
    void queries.invalidateQueries({ queryKey: [...returnsKey(branchId), 'eligible'] });
    if (!server) onCreated(next);
    return next.data;
  };

  const { field, errorOf, onSubmit, busy, form } = useApiForm(
    returnSchema,
    initial,
    async (values) => {
      setProblem(null);
      try {
        const saved = wanted.current === 'save' || unsaved.current || !server ? await save(values) : server.data;
        if (wanted.current === 'post' && !saved.needsAnotherPerson) setPosting(true);
      } catch (error) {
        setMessage(null);
        setProblem(error);
        throw error; // the form shows the errors of single fields
      }
    },
    SERVER_NAMES,
  );
  const { fields, append, remove, replace } = useFieldArray({ control: form.control, name: 'lines' });
  const supplier = form.watch('supplier');
  const lines = form.watch('lines');
  const lineErrors = form.formState.errors.lines;
  const wrongLines = fields.flatMap((_, i) => (lineErrors?.[i] ? [i + 1] : []));

  // A draft is opened to add to it; a new return starts with its supplier.
  useEffect(() => {
    if (record) scan.current?.focus();
    else form.setFocus('supplier');
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- only when it opens
  }, []);

  const send = (what: 'save' | 'post') => {
    wanted.current = what;
    void onSubmit();
  };
  const addMedicine = (choice: Choice | null) => {
    if (!choice) return;
    const now = form.getValues('lines');
    const waiting = now.findIndex((l) => l.medicineId === choice.id && l.batchId === '');
    if (waiting >= 0) return form.setFocus(`lines.${waiting}.quantity`); // scanned twice
    append(newLine(choice.id, choice.label), { focusName: `lines.${now.length}.quantity` });
    changed();
  };
  const addExpiring = async () => {
    setSearching(true);
    setProblem(null);
    try {
      const { items } = await apiFetch<{ items: EligibleBatch[] }>(withQuery(`${returnsPath(branchId)}/eligible-batches`, { supplierId: supplier!.id, expiring: 'true', returnId: server?.data.id }));
      const next = withExpiring(form.getValues('lines'), items, (b) => nameOf(b.medicine));
      if (items.length > 0) {
        replace(next.lines);
        form.clearErrors('lines');
        changed();
      }
      setMessage(items.length === 0 ? t('expiring.none') : next.left > 0 ? t('expiring.left', { medicines: formatNumber(next.left, format) }) : t('expiring.added'));
    } catch (error) {
      setMessage(null);
      setProblem(error);
    } finally {
      setSearching(false);
    }
  };
  const overwrite = async () => {
    try {
      etag.current = (await apiFetchWithEtag<SupplierReturn>(path())).etag ?? undefined;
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
    } else if (e.key === 'Enter' && e.target instanceof HTMLInputElement) {
      const handled = e.defaultPrevented; // a list took it to pick a choice
      e.preventDefault();
      if (!handled) scan.current?.focus();
    }
  };

  const controlled = server !== undefined && hasControlled(server.data);
  // Saving a change makes the user one of those who wrote it.
  const needsAnother = controlled && (server.data.needsAnotherPerson || hasChanges);
  const outdated = problem instanceof ApiError && problem.status === 412;
  const noLines = errorOf('lines');
  return (
    <>
      <PageHeader title={t(server ? 'edit' : 'new')} description={server && <SupplierReturnStatus status="Draft" />}>
        {server && (
          <Button variant="danger" onClick={() => setDeleting(true)}>
            {t('discard')}
          </Button>
        )}
      </PageHeader>
      <form onSubmit={onSubmit} onChange={() => changed()} onKeyDown={onKeyDown} noValidate>
        <div className="mb-6 grid items-start gap-4 sm:grid-cols-2">
          <Controller
            control={form.control}
            name="supplier"
            render={({ field: f }) => (
              <Combobox
                ref={f.ref}
                label={t('supplier')}
                hint={supplier ? undefined : t('supplierFirst')}
                error={errorOf('supplier')}
                value={f.value}
                onChange={(choice) => {
                  if (choice?.id === f.value?.id) return;
                  f.onChange(choice);
                  form.getValues('lines').forEach((_, i) => form.setValue(`lines.${i}.batchId`, '')); // batches of the other supplier
                  changed();
                }}
                {...supplierChoices(format.language, '')}
              />
            )}
          />
          <SelectField label={t('reason')} {...field('reasonCode')}>
            <option value="">{t('common:choose')}</option>
            {REASONS.map((r) => (
              <option key={r} value={r}>
                {t(`reasons.${r}`)}
              </option>
            ))}
          </SelectField>
        </div>
        <Section
          title={t('lines')}
          actions={
            <Button variant="secondary" disabled={!supplier} busy={searching} onClick={() => void addExpiring()}>
              {t('expiring.add')}
            </Button>
          }
        >
          <div className="mb-4 rounded-md border border-line bg-surface">
            {fields.length === 0 ? (
              <p className="p-6 text-center text-muted">{t('noLines')}</p>
            ) : (
              <ol>
                {fields.map((f, i) => (
                  <ReturnLineRow
                    key={f.id}
                    branchId={branchId}
                    supplierId={supplier?.id}
                    returnId={server?.data.id}
                    index={i}
                    line={lines[i] ?? f}
                    quantity={field(`lines.${i}.quantity`)}
                    batch={field(`lines.${i}.batchId`)}
                    canChoose={canChoose}
                    held={hasChanges ? undefined : server?.data.lines.filter((l) => l.medicine.id === f.medicineId && (lines[i]?.batchId ? l.batchId === lines[i].batchId : l.selectionMode === 'Fefo'))}
                    onRemove={() => {
                      remove(i);
                      changed();
                      scan.current?.focus();
                    }}
                  />
                ))}
              </ol>
            )}
          </div>
          {fields.length < MAX_LINES ? (
            // What is typed to search is no change of the return.
            <div className="max-w-xl" onChange={(e) => e.stopPropagation()}>
              <Combobox ref={scan} label={t('scan')} hint={t('scanHint')} value={null} onChange={addMedicine} {...medicines} />
            </div>
          ) : (
            <p className="text-muted">{t('limit', { max: formatNumber(MAX_LINES, format) })}</p>
          )}
        </Section>
        <div className="max-w-xl">
          <TextAreaField label={t('notes')} dir="auto" maxLength={1000} {...field('notes')} />
        </div>
        <div className="mt-6 space-y-4">
          {server && (
            <p>
              {t(hasChanges ? 'totalBefore' : 'total')}: <bdi className="font-semibold">{formatMoney(server.data.totalValue, format)}</bdi>
            </p>
          )}
          {message && <Alert>{message}</Alert>}
          {noLines && <Alert tone="danger">{errorText(noLines)}</Alert>}
          {wrongLines.length > 0 && <Alert tone="danger">{t('wrongLines', { lines: wrongLines.map((n) => formatNumber(n, format)).join(format.language === 'ar' ? '، ' : ', ') })}</Alert>}
          {outdated ? (
            <Alert tone="danger">
              <p>{t('conflict.text')}</p>
              <div className="mt-3 flex flex-wrap gap-3 text-ink">
                <Button variant="secondary" onClick={() => void overwrite()}>
                  {t('conflict.overwrite')}
                </Button>
                <Button variant="secondary" onClick={() => void onReload()}>
                  {t('conflict.reload')}
                </Button>
              </div>
            </Alert>
          ) : (
            <ErrorAlert error={problem} />
          )}
          {hasCode(problem, 'PROCUREMENT.RETURN_NOT_DRAFT') && (
            <Button variant="secondary" onClick={() => void onReload()}>
              {t('common:reload')}
            </Button>
          )}
          {canPost && controlled && <Alert tone="warning">{t(needsAnother ? 'secondPerson.required' : 'secondPerson.untouched')}</Alert>}
          <div className="flex flex-wrap gap-3">
            <Button type="button" variant={canPost && !needsAnother ? 'secondary' : 'primary'} busy={busy} onClick={() => send('save')}>
              {t('save')}
            </Button>
            {canPost && !needsAnother && (
              <Button busy={busy} onClick={() => send('post')}>
                {t('post.open')}
              </Button>
            )}
            <ButtonLink to={returnsPage(branchId)} variant="secondary">
              {t('close')}
            </ButtonLink>
          </div>
          <p className="text-sm text-muted">{t('keys')}</p>
        </div>
      </form>
      {posting && server && (
        <PostReturnDialog
          branchId={branchId}
          record={{ data: server.data, etag: etag.current ?? null }}
          onPosted={(posted) => {
            changed(false);
            onPosted(posted);
          }}
          onReload={onReload}
          onClose={() => setPosting(false)}
        />
      )}
      {deleting && (
        <ConfirmDialog
          title={t('discard')}
          confirmLabel={t('common:delete')}
          danger
          onClose={() => setDeleting(false)}
          onConfirm={async () => {
            await apiFetch(path(), { method: 'DELETE' });
            changed(false);
            await navigate(returnsPage(branchId), { state: { message: 'discarded' } });
            void queries.invalidateQueries({ queryKey: [...returnsKey(branchId), 'list'] });
          }}
        >
          <p>{t('discardHelp')}</p>
        </ConfirmDialog>
      )}
      <UnsavedWarning unsaved={unsaved} />
    </>
  );
}
