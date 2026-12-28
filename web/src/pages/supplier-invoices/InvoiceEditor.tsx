import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, apiFetchWithEtag, hasCode, withQuery } from '../../api/client';
import { dayIn, formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { errorCodes } from '../receipts/lineRow';
import { receiptsPage } from '../receipts/receipts';
import type { Supplier } from '../suppliers/suppliers';
import { CancelInvoiceDialog } from './CancelInvoiceDialog';
import { invoiceBody, invoiceSchema, invoiceValues, withRows, type InvoiceValues } from './invoiceForm';
import { InvoiceLineRow } from './InvoiceLineRow';
import { InvoiceProblem } from './InvoiceProblem';
import { invoicesPage, invoicesPath, type Invoice, type InvoiceMatch, type SourceLine } from './invoices';
import { InvoiceStatus } from './InvoiceStatus';
import { InvoiceTotals } from './InvoiceTotals';
import { PostInvoiceDialog } from './PostInvoiceDialog';

interface Props {
  branchId: string;
  /** Missing for a new invoice. */
  record?: Versioned<Invoice>;
  supplier: Pick<Supplier, 'id' | 'nameAr' | 'nameEn' | 'status'> & { paymentTermsDays?: number };
  /** The lines of the invoice first, then what else can be invoiced. */
  rows: SourceLine[];
  /** There are more received lines than the server offers. */
  hasMore: boolean;
  /** The receipt a new invoice was started from. */
  receiptId: string;
  onOtherSupplier: () => void;
  onCreated: (record: Versioned<Invoice>) => void;
  onFinished: (record: Versioned<Invoice>) => void;
  onReload: () => unknown;
}

/** What sending the form is for: only saving, also comparing it with what was received, or posting it after the user confirmed. */
type Intent = 'save' | 'match' | 'post';

/** A draft supplier invoice (US-05-13): the received lines of the supplier are ticked, and corrected to what the paper says. */
export function InvoiceEditor({ branchId, record, supplier, rows: offered, hasMore, receiptId, onOtherSupplier, onCreated, onFinished, onReload }: Props) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const keyFor = useIdempotencyKey();
  const intent = useRef<Intent>('save');
  const reason = useRef('');
  /** As they were when the editor opened: the inputs belong to these rows. */
  const [rows] = useState(offered);
  const [receipts] = useState(() => [...new Set(rows.map((r) => r.receiptId))].map((id) => rows.flatMap((source, index) => (source.receiptId === id ? [{ source, index }] : []))));
  /** What is left of a line, where the server said that it is less than shown. */
  const [left, setLeft] = useState<Record<string, number>>({});

  /** The draft as the server has it: what is typed here is newer. */
  const [server, setServer] = useState(record);
  const etag = useRef(record?.etag ?? undefined);
  const unsaved = useRef(false);
  const [hasChanges, setHasChanges] = useState(false);
  const [saved, setSaved] = useState(false);
  const [problem, setProblem] = useState<unknown>(null);
  const [match, setMatch] = useState<InvoiceMatch | null>(null);
  const [dialog, setDialog] = useState<'cancel' | 'supplier' | null>(null);

  const today = dayIn(format.timeZone);
  const [initial] = useState(() => invoiceValues(record?.data, rows, today, receiptId));
  const path = (id = server!.data.id) => `${invoicesPath(branchId)}/${id}`;

  const changed = (now = true) => {
    unsaved.current = now;
    setHasChanges(now);
    if (now) setSaved(false);
  };

  const save = async (values: InvoiceValues): Promise<string> => {
    // oxlint-disable-next-line react/immutability -- runs only when the form below is sent
    const typed = () => JSON.stringify(form.getValues());
    const sent = typed();
    const next = await apiFetchWithEtag<Invoice>(server ? path() : invoicesPath(branchId), { method: server ? 'PUT' : 'POST', body: invoiceBody(values, supplier.id), ifMatch: etag.current });
    etag.current = next.etag ?? undefined;
    changed(typed() !== sent); // the user may go on typing while the answer is on its way
    if (form.getValues('dueDate') === '') form.setValue('dueDate', next.data.dueDate);
    setServer(next);
    setSaved(true);
    if (!server) onCreated(next);
    return next.data.id;
  };

  const { field, errorOf, onSubmit, busy, form } = useApiForm(
    invoiceSchema,
    initial,
    async (values) => {
      const wanted = intent.current;
      setProblem(null);
      try {
        if (!values.lines.some((l) => l.included)) return setProblem('lines');
        const id = wanted === 'save' || unsaved.current || !server ? await save(values) : server.data.id;
        if (wanted === 'match') {
          setMatch(await apiFetch<InvoiceMatch>(`${path(id)}/match`, { method: 'POST' }));
        } else if (wanted === 'post') {
          const body = { varianceReason: reason.current || null };
          const posted = await apiFetchWithEtag<Invoice>(`${path(id)}/post`, { method: 'POST', body, ifMatch: etag.current, idempotencyKey: keyFor({ id, etag: etag.current, body }) });
          changed(false);
          onFinished(posted);
        }
      } catch (refusal) {
        // The tolerance in the settings changed since the comparison.
        if (hasCode(refusal, 'PROCUREMENT.INVOICE_VARIANCE_APPROVAL_REQUIRED')) return setMatch(refusal.extensions.match as InvoiceMatch);
        const error = withRows(refusal, values.lines);
        if (hasCode(error, 'PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED')) setLeft((l) => ({ ...l, ...(error.extensions.remainingPacks as Record<string, number>) }));
        setMatch(null);
        setSaved(false);
        setProblem(error);
        throw error; // the form shows the errors of single fields
      }
    },
  );
  const lineErrors = form.formState.errors.lines;
  const wrongLines = rows.filter((_, i) => lineErrors?.[i]).length;

  // oxlint-disable-next-line react-hooks/exhaustive-deps -- only when it opens
  useEffect(() => form.setFocus('supplierInvoiceNumber'), []);

  const send = (wanted: Intent) => {
    intent.current = wanted;
    void onSubmit();
  };
  const overwrite = async () => {
    try {
      etag.current = (await apiFetchWithEtag<Invoice>(path())).etag ?? undefined;
      send('save');
    } catch (error) {
      setProblem(error);
    }
  };
  const include = (indexes: number[]) => {
    for (const i of indexes) form.setValue(`lines.${i}.included`, true);
    changed();
  };

  /** Enter moves to the next input instead of sending the form. */
  const onKeyDown = (e: KeyboardEvent<HTMLFormElement>) => {
    if ((e.ctrlKey || e.metaKey) && e.code === 'KeyS') {
      e.preventDefault();
      if (!busy) send('save');
      return;
    }
    if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement)) return;
    e.preventDefault();
    const inputs = [...e.currentTarget.querySelectorAll<HTMLInputElement>('input')];
    inputs[inputs.indexOf(e.target) + 1]?.focus();
  };

  const calculated = new Map(server?.data.lines.map((l) => [l.goodsReceiptLineId, l]));

  return (
    <>
      <PageHeader
        title={t(server ? 'edit' : 'new')}
        description={
          <div className="flex flex-wrap items-center gap-3">
            <bdi>{localName(supplier, format.language)}</bdi>
            {server && <InvoiceStatus status="Draft" />}
          </div>
        }
      >
        {server ? (
          <Button variant="danger" onClick={() => setDialog('cancel')}>
            {t('cancel.draft')}
          </Button>
        ) : (
          <Button variant="secondary" onClick={() => (hasChanges ? setDialog('supplier') : onOtherSupplier())}>
            {t('otherSupplier')}
          </Button>
        )}
      </PageHeader>
      {supplier.status === 'Inactive' && (
        <div className="mb-4">
          <Alert tone="warning">{t('supplierInactive')}</Alert>
        </div>
      )}
      <form onSubmit={onSubmit} onChange={() => changed()} onKeyDown={onKeyDown} noValidate>
        <Section title={t('paper')}>
          <div className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
            <TextField label={t('supplierNumber')} dir="ltr" autoComplete="off" maxLength={50} {...field('supplierInvoiceNumber')} />
            <TextField label={t('invoiceDate')} type="date" max={today} {...field('invoiceDate')} />
            <TextField
              label={t('dueDate')}
              type="date"
              hint={supplier.paymentTermsDays === undefined ? undefined : t('dueDateHint', { days: formatNumber(supplier.paymentTermsDays, format) })}
              {...field('dueDate')}
            />
            <TextField label={t('statedTotal')} hint={t('statedTotalHint')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={18} {...field('supplierStatedTotal')} />
            <TextField label={t('headerDiscount')} hint={t('headerDiscountHint')} dir="ltr" inputMode="decimal" autoComplete="off" maxLength={18} {...field('headerDiscountAmount')} />
          </div>
        </Section>
        <Section title={t('received')}>
          <p className="mb-3 text-muted">{t('receivedHelp')}</p>
          {rows.length === 0 && <p className="rounded-md border border-line bg-surface p-6 text-center text-muted">{t('nothingReceived')}</p>}
          <div className="space-y-4">
            {receipts.map((lines) => {
              const { receiptNumber, receiptDate, receiptId: id } = lines[0].source;
              return (
                <section key={id} aria-label={t('receiptOf', { number: receiptNumber })} className="rounded-md border border-line bg-surface">
                  <div className="flex flex-wrap items-center justify-between gap-2 border-b border-line px-3 py-2">
                    <h3>
                      <Link to={`${receiptsPage(branchId)}/${id}`} className="text-accent underline">
                        <bdi dir="ltr">{receiptNumber}</bdi>
                      </Link>{' '}
                      <bdi className="text-sm text-muted">{formatDate(receiptDate, format)}</bdi>
                    </h3>
                    <Button variant="quiet" className="px-2! py-0.5! text-sm" aria-label={t('wholeReceiptOf', { number: receiptNumber })} onClick={() => include(lines.map((l) => l.index))}>
                      {t('wholeReceipt')}
                    </Button>
                  </div>
                  <ul>
                    {lines.map(({ source, index }) => (
                      <InvoiceLineRow
                        key={source.id}
                        index={index}
                        source={source}
                        remaining={left[source.id] ?? source.remainingPacks}
                        control={form.control}
                        register={form.register}
                        errors={errorCodes(lineErrors?.[index])}
                        saved={calculated.get(source.id)}
                      />
                    ))}
                  </ul>
                </section>
              );
            })}
          </div>
          {hasMore && <p className="mt-3 text-muted">{t('more')}</p>}
        </Section>
        <div className="max-w-xl">
          <TextAreaField label={t('notes')} dir="auto" maxLength={1000} {...field('notes')} />
        </div>
        <div className="mt-6 space-y-4">
          {server && (
            <Section title={t(hasChanges ? 'totalsBefore' : 'totals')}>
              <InvoiceTotals invoice={server.data} />
            </Section>
          )}
          <div role="status" className="empty:hidden">
            {saved && <p className="rounded-md bg-accent-soft px-4 py-3">{t('messages.saved')}</p>}
          </div>
          {wrongLines > 0 && <Alert tone="danger">{t('wrongLines', { number: formatNumber(wrongLines, format) })}</Alert>}
          {problem === 'lines' || errorOf('lines') ? (
            <Alert tone="danger">{t('chooseLines')}</Alert>
          ) : (
            <InvoiceProblem
              error={problem}
              sameNumber={`${invoicesPage(branchId)}${withQuery('', { supplierId: supplier.id, number: form.getValues('supplierInvoiceNumber').trim() })}`}
              onOverwrite={() => void overwrite()}
              onReload={onReload}
            />
          )}
          <div className="flex flex-wrap gap-3">
            <Button variant="secondary" busy={busy} onClick={() => send('save')}>
              {t('save')}
            </Button>
            <Button busy={busy} onClick={() => send('match')}>
              {t('post.open')}
            </Button>
            <ButtonLink to={invoicesPage(branchId)} variant="secondary">
              {t('close')}
            </ButtonLink>
          </div>
          <p className="text-sm text-muted">{t('keys')}</p>
        </div>
      </form>
      {match && server && (
        <PostInvoiceDialog
          invoice={server.data}
          match={match}
          busy={busy}
          onConfirm={(typed) => {
            reason.current = typed;
            send('post');
          }}
          onClose={() => setMatch(null)}
        />
      )}
      {dialog === 'cancel' && server && (
        <CancelInvoiceDialog
          invoice={server.data}
          path={path()}
          onClose={() => setDialog(null)}
          onCancelled={(cancelled) => {
            changed(false);
            onFinished(cancelled);
          }}
          onReload={onReload}
        />
      )}
      {dialog === 'supplier' && (
        <ConfirmDialog title={t('otherSupplier')} confirmLabel={t('otherSupplier')} danger onClose={() => setDialog(null)} onConfirm={async () => onOtherSupplier()}>
          <p>{t('otherSupplierHelp')}</p>
        </ConfirmDialog>
      )}
      <UnsavedWarning unsaved={unsaved} />
    </>
  );
}
