import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { Controller, useFieldArray } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { apiFetch, apiFetchWithEtag, hasCode } from '../../api/client';
import { useCan } from '../../auth/session';
import { dayIn, formatMoney, formatNumber } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { COLUMNS, errorCodes, moveOnEnter } from './lineRow';
import { OrderLink } from './OrderLink';
import { PostDialog } from './PostDialog';
import { MAX_LINES, newLine, orderedValues, receiptBody, receiptSchema, receiptValues, SERVER_NAMES, withLine, type ReceiptValues } from './receiptForm';
import { ReceiptLineRow } from './ReceiptLineRow';
import { ReceiptProblem } from './ReceiptProblem';
import { receiptsKey, receiptsPage, receiptsPath, type OrderedLine, type Receipt, type ReceiptLine, type ReceivableOrder, type ShortShelfLife } from './receipts';
import { ReceiptStatus } from './ReceiptStatus';

interface Props {
  branchId: string;
  /** Missing for a new receipt. */
  record?: Versioned<Receipt>;
  /** What a new receipt is for: its lines start with the packs that are still to come. */
  order?: ReceivableOrder;
  onCreated: (record: Versioned<Receipt>) => void;
  onPosted: (record: Versioned<Receipt>) => void;
  /** Drops what was typed and opens the newest version. */
  onReload: () => unknown;
}

/**
 * What sending the form is for: only saving, also checking whether it can be posted, or posting it after the user confirmed.
 */
type Intent = 'save' | 'check' | 'post';

const headings = ['medicine', 'line.batch', 'line.expiry', 'line.paid', 'line.bonus', 'line.cost', 'line.discount', 'line.net'];

const orderedOf = (receipt?: Receipt) => (receipt?.lines ?? []).flatMap((l) => (l.orderLine ? [[l.medicine.id, l.orderLine] as const] : []));

/**
 * A draft goods receipt (US-05-04), made for a barcode scanner and the keyboard: scan a medicine, then Enter moves from its
 * batch to the expiry date, the packs, the bonus and the cost, and back to the scanner.
 */
export function ReceiptEditor({ branchId, record, order, onCreated, onPosted, onReload }: Props) {
  const { t } = useTranslation('receipts');
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const names = useMedicineNames();
  const medicines = useMedicineChoices();
  const canPost = useCan('procurement.receipts.post');
  const keyFor = useIdempotencyKey();
  const scan = useRef<HTMLInputElement>(null);
  const intent = useRef<Intent>('save');

  /** The draft as the server has it: what is typed here is newer. */
  const [server, setServer] = useState(record);
  const etag = useRef(record?.etag ?? undefined);
  const unsaved = useRef(false);
  const [hasChanges, setHasChanges] = useState(false);
  const [calculated, setCalculated] = useState(() => new Map(record?.data.lines.map((l) => [l.id, l])));
  const [message, setMessage] = useState<string | null>(null);
  const [problem, setProblem] = useState<unknown>(null);
  /** The lines that need a reason before posting; an empty list only asks for a confirmation. */
  const [asking, setAsking] = useState<ShortShelfLife[] | null>(null);
  const [deleting, setDeleting] = useState(false);

  const today = dayIn(format.timeZone);
  const nameOf = ({ medicine }: Pick<ReceiptLine, 'medicine'>) => [names(medicine).primary, medicine.strengthText].filter(Boolean).join(' · ');
  const [initial] = useState(() => ({ ...receiptValues(record?.data, today, format.language, nameOf), ...(order && orderedValues(order, format.language, nameOf)) }));
  const [purchaseOrder] = useState(record?.data.purchaseOrder ?? order);
  /** What was ordered, by medicine. */
  const [ordered, setOrdered] = useState(() => new Map<string, OrderedLine>([...(order?.lines ?? []).map((l) => [l.medicine.id, l] as const), ...orderedOf(record?.data)]));
  const path = (id = server!.data.id) => `${receiptsPath(branchId)}/${id}`;

  const changed = (now = true) => {
    unsaved.current = now;
    setHasChanges(now);
    if (now) setMessage(null);
  };

  const save = async (values: ReceiptValues): Promise<string> => {
    // The user may go on typing while the answer is on its way: only lines that are still the same get their amounts.
    // oxlint-disable-next-line react/immutability -- runs only when the form below is sent
    const lineTexts = () => new Map(form.getValues('lines').map((l) => [l.key, JSON.stringify(l)]));
    const [sent, sentLines] = [JSON.stringify(form.getValues()), lineTexts()];
    const next = await apiFetchWithEtag<Receipt>(server ? path() : receiptsPath(branchId), { method: server ? 'PUT' : 'POST', body: { ...receiptBody(values), purchaseOrderId: purchaseOrder?.id }, ifMatch: etag.current });
    etag.current = next.etag ?? undefined;
    const now = lineTexts();
    setCalculated(new Map(values.lines.flatMap((l, i) => (now.get(l.key) === sentLines.get(l.key) ? [[l.key, next.data.lines[i]] as const] : []))));
    setOrdered((known) => new Map([...known, ...orderedOf(next.data)]));
    changed(JSON.stringify(form.getValues()) !== sent);
    setServer(next);
    setMessage('saved');
    if (!server) onCreated(next);
    return next.data.id;
  };

  const { field, errorOf, onSubmit, busy, form } = useApiForm(
    receiptSchema,
    initial,
    async (values) => {
      const wanted = intent.current;
      setProblem(null);
      try {
        const id = wanted === 'save' || unsaved.current || !server ? await save(values) : server.data.id;
        if (wanted === 'check') {
          setAsking((await apiFetch<{ shelfLifeWarnings: ShortShelfLife[] }>(`${path(id)}/validate`, { method: 'POST' })).shelfLifeWarnings);
        } else if (wanted === 'post') {
          const posted = await apiFetchWithEtag<Receipt>(`${path(id)}/post`, { method: 'POST', ifMatch: etag.current, idempotencyKey: keyFor({ id, etag: etag.current }) });
          changed(false);
          onPosted(posted);
        }
      } catch (refusal) {
        const error = withLine(refusal, values.lines);
        setAsking(null);
        setMessage(null);
        setProblem(error);
        if (hasCode(error, 'INVENTORY.PACK_SIZE_CHANGED')) changed(); // saving again takes the new pack size
        throw error; // the form shows the errors of single fields
      }
    },
    SERVER_NAMES,
  );
  const { fields, append, remove } = useFieldArray({ control: form.control, name: 'lines' });
  const lineErrors = form.formState.errors.lines;
  const wrongLines = fields.flatMap((_, i) => (lineErrors?.[i] ? [i + 1] : []));

  // A draft is opened to add to it; a new receipt starts with its supplier.
  useEffect(() => {
    if (record) scan.current?.focus();
    else form.setFocus(order ? 'supplierDeliveryNoteNumber' : 'supplier');
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- only when it opens
  }, []);

  const send = (wanted: Intent) => {
    intent.current = wanted;
    void onSubmit();
  };
  const addMedicine = (choice: Choice | null) => {
    if (!choice) return;
    const lines = form.getValues('lines');
    const waiting = lines.findIndex((l) => l.medicineId === choice.id && l.batchNumber.trim() === '');
    if (waiting >= 0) return form.setFocus(`lines.${waiting}.batchNumber`); // scanned twice
    append(newLine(choice.id, choice.label), { focusName: `lines.${lines.length}.batchNumber` });
    changed();
  };
  const removeLine = useCallback(
    (key: string) => {
      remove(form.getValues('lines').findIndex((l) => l.key === key));
      unsaved.current = true;
      setHasChanges(true);
      setMessage(null);
      scan.current?.focus();
    },
    [form, remove],
  );
  const overwrite = async () => {
    try {
      etag.current = (await apiFetchWithEtag<Receipt>(path())).etag ?? undefined;
      send('save');
    } catch (error) {
      setProblem(error);
    }
  };
  const confirmPosting = (reasons: Map<number, string>) => {
    reasons.forEach((reason, line) => form.setValue(`lines.${line}.shelfLifeOverrideReason`, reason));
    if (reasons.size > 0) changed();
    send('post');
  };

  const onKeyDown = (e: KeyboardEvent<HTMLFormElement>) => {
    if ((e.ctrlKey || e.metaKey) && e.code === 'KeyS') {
      e.preventDefault();
      if (!busy) send('save');
      return;
    }
    moveOnEnter(e, scan.current);
  };

  const rows = useMemo(() => fields.map((f) => ({ id: f.id, key: f.key, medicineId: f.medicineId, name: f.medicineName, hasDetails: f.manufactureDate !== '' || f.shelfLifeOverrideReason !== '' })), [fields]);

  return (
    <>
      <PageHeader title={t(server ? 'edit' : 'new')} description={server && <ReceiptStatus status="Draft" />}>
        {server && (
          <Button variant="danger" onClick={() => setDeleting(true)}>
            {t('delete')}
          </Button>
        )}
      </PageHeader>
      <form onSubmit={onSubmit} onChange={() => changed()} onKeyDown={onKeyDown} noValidate>
        <Section title={t('delivery')}>
          {purchaseOrder && (
            <p className="mb-4">
              {t('order.title')}: <OrderLink order={purchaseOrder} />
              <span className="block text-sm text-muted">{t('order.help')}</span>
            </p>
          )}
          <div data-header className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-4">
            {purchaseOrder ? (
              <dl className="space-y-1">
                <dt className="font-medium">{t('supplier')}</dt>
                <dd>
                  <bdi>{initial.supplier?.label}</bdi>
                </dd>
              </dl>
            ) : (
              <Controller
                control={form.control}
                name="supplier"
                render={({ field: f }) => (
                  <Combobox
                    ref={f.ref}
                    label={t('supplier')}
                    error={errorOf('supplier')}
                    value={f.value}
                    onChange={(choice) => {
                      f.onChange(choice);
                      changed();
                    }}
                    {...supplierChoices(format.language)}
                  />
                )}
              />
            )}
            <TextField label={t('deliveryNote')} dir="ltr" autoComplete="off" maxLength={50} {...field('supplierDeliveryNoteNumber')} />
            <TextField label={t('invoiceReference')} dir="ltr" autoComplete="off" maxLength={50} {...field('supplierInvoiceReference')} />
            <TextField label={t('deliveryDate')} type="date" max={today} min={dayIn(format.timeZone, -90)} {...field('supplierDeliveryDate')} />
          </div>
          {server?.data.supplier.status === 'Inactive' && (
            <div className="mt-4">
              <Alert tone="warning">{t('supplierInactive')}</Alert>
            </div>
          )}
        </Section>
        <Section title={t('lines')}>
          <div className="mb-4 rounded-md border border-line bg-surface">
            {rows.length === 0 ? (
              <p className="p-6 text-center text-muted">{t('noLines')}</p>
            ) : (
              <>
                <div aria-hidden className={`hidden gap-2 border-b border-line px-3 py-2 text-sm font-semibold lg:grid ${COLUMNS}`}>
                  {headings.map((h) => (
                    <span key={h} className={h === 'line.net' ? 'text-end' : undefined}>
                      {t(h)}
                    </span>
                  ))}
                </div>
                <ol>
                  {rows.map((row, i) => (
                    <ReceiptLineRow
                      key={row.id}
                      index={i}
                      lineKey={row.key}
                      name={row.name}
                      hasDetails={row.hasDetails}
                      register={form.register}
                      setValue={form.setValue}
                      errors={errorCodes(lineErrors?.[i])}
                      saved={calculated.get(row.key)}
                      ordered={ordered.get(row.medicineId)}
                      onRemove={removeLine}
                    />
                  ))}
                </ol>
              </>
            )}
          </div>
          {rows.length < MAX_LINES ? (
            // What is typed to search is no change of the receipt.
            <div className="max-w-xl" onChange={(e) => e.stopPropagation()}>
              <Combobox ref={scan} label={t('scan')} hint={t('scanHint')} value={null} onChange={addMedicine} {...medicines} />
            </div>
          ) : (
            <p className="text-muted">{t('limit', { count: MAX_LINES })}</p>
          )}
        </Section>
        <div className="max-w-xl">
          <TextAreaField label={t('notes')} dir="auto" maxLength={1000} {...field('notes')} />
        </div>
        <div className="mt-6 space-y-4">
          <p role="status">
            {server && (
              <>
                {t(hasChanges ? 'totalBefore' : 'total')}: <bdi className="font-semibold">{formatMoney(server.data.totalNetAmount, format)}</bdi>
              </>
            )}
          </p>
          {message && <Alert>{t(`messages.${message}`)}</Alert>}
          {wrongLines.length > 0 && <Alert tone="danger">{t('wrongLines', { lines: wrongLines.map((n) => formatNumber(n, format)).join(format.language === 'ar' ? '، ' : ', ') })}</Alert>}
          <ReceiptProblem error={problem} onOverwrite={() => void overwrite()} onReload={onReload} />
          <div className="flex flex-wrap gap-3">
            <Button type="button" variant={canPost ? 'secondary' : 'primary'} busy={busy} onClick={() => send('save')}>
              {t('save')}
            </Button>
            {canPost && (
              <Button busy={busy} onClick={() => send('check')}>
                {t('post.open')}
              </Button>
            )}
            <ButtonLink to={receiptsPage(branchId)} variant="secondary">
              {t('close')}
            </ButtonLink>
          </div>
          <p className="text-sm text-muted">{t('keys')}</p>
        </div>
      </form>
      {asking && server && (
        <PostDialog
          warnings={asking.map((w) => ({ ...w, name: form.getValues(`lines.${w.line}.medicineName`), batchNumber: form.getValues(`lines.${w.line}.batchNumber`), reason: form.getValues(`lines.${w.line}.shelfLifeOverrideReason`) }))}
          receipt={server.data}
          busy={busy}
          onConfirm={confirmPosting}
          onClose={() => setAsking(null)}
        />
      )}
      {deleting && (
        <ConfirmDialog
          title={t('delete')}
          confirmLabel={t('common:delete')}
          danger
          onClose={() => setDeleting(false)}
          onConfirm={async () => {
            await apiFetch(path(), { method: 'DELETE' });
            changed(false);
            await navigate(receiptsPage(branchId), { state: { message: 'deleted' } });
            void queries.invalidateQueries({ queryKey: [...receiptsKey(branchId), 'list'] });
          }}
        >
          <p>{t('deleteHelp')}</p>
        </ConfirmDialog>
      )}
      <UnsavedWarning unsaved={unsaved} />
    </>
  );
}
