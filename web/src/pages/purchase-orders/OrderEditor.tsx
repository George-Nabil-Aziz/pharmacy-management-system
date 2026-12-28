import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { Controller, useFieldArray } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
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
import { TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import type { Medicine } from '../catalog/catalog';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { errorCodes, moveOnEnter } from '../receipts/lineRow';
import { MAX_LINES, SERVER_NAMES } from '../receipts/receiptForm';
import { ReceiptProblem } from '../receipts/ReceiptProblem';
import { supplierChoices } from '../suppliers/suppliers';
import { COLUMNS, OrderLineRow } from './OrderLineRow';
import { orderBody, orderSchema, ordersPage, ordersPath, orderValues, packCost, type Credit, type Order, type OrderLine, type OrderValues } from './orders';
import { OrderStatus } from './OrderStatus';
import { StepDialog } from './StepDialog';
import { SubmitDialog } from './SubmitDialog';

interface Props {
  branchId: string;
  /** Missing for a new order. */
  record?: Versioned<Order>;
  onCreated: (record: Versioned<Order>) => void;
  onSubmitted: (record: Versioned<Order>) => void;
  onCancelled: (record: Versioned<Order>) => void;
  /** Drops what was typed and opens the newest version. */
  onReload: () => unknown;
}

/** What sending the form is for: only saving, also asking whether to submit it, or submitting it after the user confirmed. */
type Intent = 'save' | 'ask' | 'submit';

const headings = ['medicine', 'line.packs', 'line.bonus', 'line.cost', 'line.amount'];

/** A draft purchase order (US-05-09). Like a goods receipt it is made for a barcode scanner and the Enter key. */
export function OrderEditor({ branchId, record, onCreated, onSubmitted, onCancelled, onReload }: Props) {
  const { t } = useTranslation('purchaseOrders');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const medicines = useMedicineChoices();
  const canCancel = useCan('procurement.purchase-orders.cancel');
  const seesCosts = useCan('catalog.costs.read');
  const keyFor = useIdempotencyKey();
  const scan = useRef<HTMLInputElement>(null);
  const intent = useRef<Intent>('save');

  /** The draft as the server has it: what is typed here is newer. */
  const [server, setServer] = useState(record);
  const etag = useRef(record?.etag ?? undefined);
  const unsaved = useRef(false);
  const [hasChanges, setHasChanges] = useState(false);
  const [calculated, setCalculated] = useState(() => new Map(record?.data.lines.map((l) => [l.id, l])));
  const [saved, setSaved] = useState(false);
  const [problem, setProblem] = useState<unknown>(null);
  const [asking, setAsking] = useState(false);
  /** The order exceeds the credit limit and may be submitted anyway; the amounts only for those who may see them. */
  const [exceeded, setExceeded] = useState<{ credit?: Credit } | null>(null);
  const [cancelling, setCancelling] = useState(false);

  const [initial] = useState(() => orderValues(record?.data, format.language, (l: OrderLine) => [names(l.medicine).primary, l.medicine.strengthText].filter(Boolean).join(' · ')));
  const path = (id = server!.data.id) => `${ordersPath(branchId)}/${id}`;

  const changed = (now = true) => {
    unsaved.current = now;
    setHasChanges(now);
    if (now) setSaved(false);
  };

  const save = async (values: OrderValues): Promise<string> => {
    // The user may go on typing while the answer is on its way: only lines that are still the same get their amounts.
    // oxlint-disable-next-line react/immutability -- runs only when the form below is sent
    const lineTexts = () => new Map(form.getValues('lines').map((l) => [l.key, JSON.stringify(l)]));
    const [sent, sentLines, body] = [JSON.stringify(form.getValues()), lineTexts(), orderBody(values)];
    const next = server
      ? await apiFetchWithEtag<Order>(path(), { method: 'PUT', body, ifMatch: etag.current })
      : await apiFetchWithEtag<Order>(ordersPath(branchId), { method: 'POST', body, idempotencyKey: keyFor(body) });
    etag.current = next.etag ?? undefined;
    const now = lineTexts();
    setCalculated(new Map(values.lines.flatMap((l, i) => (now.get(l.key) === sentLines.get(l.key) ? [[l.key, next.data.lines[i]] as const] : []))));
    changed(JSON.stringify(form.getValues()) !== sent);
    setServer(next);
    setSaved(true);
    if (!server) onCreated(next);
    return next.data.id;
  };

  const { field, errorOf, onSubmit, busy, form } = useApiForm(
    orderSchema,
    initial,
    async (values) => {
      const wanted = intent.current;
      setProblem(null);
      try {
        const id = wanted === 'save' || unsaved.current || !server ? await save(values) : server.data.id;
        if (wanted === 'ask') {
          setExceeded(null);
          setAsking(true);
        } else if (wanted === 'submit') {
          const submitted = await apiFetchWithEtag<Order>(`${path(id)}/submit`, { method: 'POST', body: { acknowledgeCreditLimit: exceeded !== null }, ifMatch: etag.current });
          changed(false);
          onSubmitted(submitted);
        }
      } catch (error) {
        if (hasCode(error, 'PROCUREMENT.CREDIT_LIMIT_ACKNOWLEDGEMENT_REQUIRED')) return setExceeded({ credit: error.extensions.credit as Credit | undefined });
        setAsking(false);
        setSaved(false);
        setProblem(error);
        throw error; // the form shows the errors of single fields
      }
    },
    SERVER_NAMES,
  );
  const { fields, append, remove } = useFieldArray({ control: form.control, name: 'lines' });
  const lineErrors = form.formState.errors.lines;
  const wrongLines = fields.flatMap((_, i) => (lineErrors?.[i] ? [i + 1] : []));

  // A draft is opened to add to it; a new order starts with its supplier.
  useEffect(() => {
    if (record) scan.current?.focus();
    else form.setFocus('supplier');
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- only when it opens
  }, []);

  const send = (wanted: Intent) => {
    intent.current = wanted;
    void onSubmit();
  };
  const addMedicine = async (choice: Choice | null) => {
    if (!choice) return;
    const lines = form.getValues('lines');
    const known = lines.findIndex((l) => l.medicineId === choice.id);
    if (known >= 0) return form.setFocus(`lines.${known}.orderedPacks`, { shouldSelect: true }); // an order has one line for a medicine
    const key = crypto.randomUUID();
    append({ key, medicineId: choice.id, medicineName: choice.label, orderedPacks: '', expectedBonusPacks: '', expectedUnitCostPerPack: '' }, { focusName: `lines.${lines.length}.orderedPacks` });
    changed();
    if (!seesCosts) return;
    // Only a suggestion: without it the cost is typed.
    const medicine = await apiFetch<Medicine>(`/catalog/medicines/${choice.id}`).catch(() => null);
    const line = form.getValues('lines').findIndex((l) => l.key === key);
    if (medicine?.lastPurchaseCost && line >= 0 && form.getValues(`lines.${line}.expectedUnitCostPerPack`) === '') form.setValue(`lines.${line}.expectedUnitCostPerPack`, packCost(medicine.lastPurchaseCost, medicine.packSize));
  };
  const removeLine = useCallback(
    (key: string) => {
      remove(form.getValues('lines').findIndex((l) => l.key === key));
      unsaved.current = true;
      setHasChanges(true);
      setSaved(false);
      scan.current?.focus();
    },
    [form, remove],
  );
  const overwrite = async () => {
    try {
      etag.current = (await apiFetchWithEtag<Order>(path())).etag ?? undefined;
      send('save');
    } catch (error) {
      setProblem(error);
    }
  };
  const onKeyDown = (e: KeyboardEvent<HTMLFormElement>) => {
    if ((e.ctrlKey || e.metaKey) && e.code === 'KeyS') {
      e.preventDefault();
      if (!busy) send('save');
      return;
    }
    moveOnEnter(e, scan.current);
  };

  const rows = useMemo(() => fields.map((f) => ({ id: f.id, key: f.key, name: f.medicineName })), [fields]);

  return (
    <>
      <PageHeader title={server?.data.number ?? t('new')} description={server && <OrderStatus status="Draft" />}>
        {server && canCancel && (
          <Button variant="danger" onClick={() => setCancelling(true)}>
            {t('steps.cancel.open')}
          </Button>
        )}
      </PageHeader>
      {server?.data.rejectionReason && (
        <div className="mb-4">
          <Alert tone="warning">
            {t('sentBack')} <bdi>{server.data.rejectionReason}</bdi>
          </Alert>
        </div>
      )}
      <form onSubmit={onSubmit} onChange={() => changed()} onKeyDown={onKeyDown} noValidate>
        <Section title={t('order')}>
          <div data-header className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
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
            <TextField label={t('expectedDate')} type="date" min={dayIn(format.timeZone)} {...field('expectedDeliveryDate')} />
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
                    <span key={h} className={h === 'line.amount' ? 'text-end' : undefined}>
                      {t(h)}
                    </span>
                  ))}
                </div>
                <ol>
                  {rows.map((row, i) => (
                    <OrderLineRow key={row.id} index={i} lineKey={row.key} name={row.name} register={form.register} errors={errorCodes(lineErrors?.[i])} saved={calculated.get(row.key)} onRemove={removeLine} />
                  ))}
                </ol>
              </>
            )}
          </div>
          {rows.length < MAX_LINES ? (
            // What is typed to search is no change of the order.
            <div className="max-w-xl" onChange={(e) => e.stopPropagation()}>
              <Combobox ref={scan} label={t('scan')} hint={t('scanHint')} value={null} onChange={(choice) => void addMedicine(choice)} {...medicines} />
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
                {t(hasChanges ? 'totalBefore' : 'total')}: <bdi className="font-semibold">{formatMoney(server.data.totalAmount, format)}</bdi>
              </>
            )}
          </p>
          {saved && <Alert>{t('saved')}</Alert>}
          {wrongLines.length > 0 && <Alert tone="danger">{t('wrongLines', { lines: wrongLines.map((n) => formatNumber(n, format)).join(format.language === 'ar' ? '، ' : ', ') })}</Alert>}
          <ReceiptProblem error={problem} onOverwrite={() => void overwrite()} onReload={onReload} />
          <div className="flex flex-wrap gap-3">
            <Button type="button" variant="secondary" busy={busy} onClick={() => send('save')}>
              {t('save')}
            </Button>
            <Button busy={busy} onClick={() => send('ask')}>
              {t('submit.open')}
            </Button>
            <ButtonLink to={ordersPage(branchId)} variant="secondary">
              {t('close')}
            </ButtonLink>
          </div>
          <p className="text-sm text-muted">{t('keys')}</p>
        </div>
      </form>
      {asking && server && <SubmitDialog order={server.data} exceeded={exceeded} busy={busy} onConfirm={() => send('submit')} onClose={() => setAsking(false)} />}
      {cancelling && server && (
        <StepDialog
          step="cancel"
          order={server.data}
          path={path()}
          etag={etag.current}
          onDone={(cancelled) => {
            changed(false);
            onCancelled(cancelled);
          }}
          onReload={onReload}
          onClose={() => setCancelling(false)}
        />
      )}
      <UnsavedWarning unsaved={unsaved} />
    </>
  );
}
