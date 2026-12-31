import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { ApiError, apiFetch, hasCode } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { addMedicine, addPrescribed, cartKey, changeCart, excessOf, learnStock, newCart, openCart, removeLine, setBatch, setDiscount, setMergedPatient, setPatient, setQuantity, setRounding, setUnit, useCart, type Cart, type CartNotice, type PendingSale, type PosMedicine } from '../../stores/cart';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useErrorText } from '../../ui/useErrorText';

import { cashKey, useOwnSession, type CashSession } from '../cash/cash';
import { OpenForm } from '../cash/OwnSession';
import { prescriptionsKey } from '../prescriptions/prescriptions';
import { doseLabelsPage } from '../sales/doseLabels';
import { salesPage, salesPath, type Sale } from '../sales/sales';
import { useInvoicePrinting } from '../sales/useInvoicePrinting';
import { patientBody, useAllergyCheck } from './allergyCheck';
import { Alternatives } from './Alternatives';
import { AllergyPanel } from './AllergyPanel';
import { ApprovalDialog } from './ApprovalDialog';
import { BatchDialog } from './BatchDialog';
import { CartLineRow } from './CartLineRow';
import { DiscountDialog } from './DiscountDialog';
import { LinkBarcodeDialog } from './LinkBarcodeDialog';
import { PatientPanel } from './PatientPanel';
import { PaymentDialog } from './PaymentDialog';
import { cartBody, isRefusal, isTooOld, pendingSale, posPath, useBranchSetting, useQuote, useStockText, type Payment } from './pos';
import { PosSearch, type PosSearchHandle } from './PosSearch';
import { PrescriptionDialog } from './PrescriptionDialog';
import { beep, useScanner } from './scanner';
import { Totals } from './Totals';

/** The browser waits this long for the answer to a sale. Afterwards its result is unknown and it is sent again with the same key. */
const TIMEOUT = 30_000;

const paidByCard = (sale: PendingSale) => (sale.body as { payments: Payment[] }).payments.some((p) => p.method === 'Card');

/** The point of sale: the cart needs an open cash session of the user (FR-06-021). */
export function PosPage() {
  const { t } = useTranslation('pos');
  const { branchId } = useParams() as { branchId: string };
  const session = useOwnSession(branchId);
  const key = cartKey(useSession((s) => s.me!.userId), branchId);
  useEffect(() => openCart(key), [key]);
  const ready = useCart((s) => s.key === key);
  // A sale without a known result can be repeated without a session: the server knows whether it was recorded.
  const waits = useCart((s) => s.key === key && s.cart.pending !== null);
  const cardCharged = useCart((s) => s.key === key && s.cart.cardCharged);
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={t('title')} />
      </div>
      <QueryView query={session}>
        {(open) =>
          open || waits ? (
            ready && <Pos key={key} cartOf={key} branchId={branchId} session={open} />
          ) : (
            <div className="space-y-4">
              {cardCharged && <Alert tone="warning">{t('cardCharged')}</Alert>}
              <OpenForm branchId={branchId} />
            </div>
          )
        }
      </QueryView>
    </>
  );
}

type OpenDialog = { kind: 'payment' | 'approval' | 'saleDiscount' | 'clear' | 'giveUp' } | { kind: 'lineDiscount' | 'batch'; line: string } | { kind: 'link'; code: string } | { kind: 'prescription'; id: string | null };
type Message = CartNotice | { kind: 'unknownBarcode'; code: string } | { kind: 'scanIgnored' } | { kind: 'error'; error: unknown };

function Pos({ branchId, cartOf, session }: { branchId: string; cartOf: string; session: CashSession | null }) {
  const { t } = useTranslation(['pos', 'doseLabels']);
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const nameOf = useMedicineNames();
  const stockText = useStockText();
  const [canDiscount, canLink, canRead, canDispense] = [useCan('sales.discounts.apply'), useCan('catalog.medicines.update'), useCan('sales.sales.read'), useCan('prescriptions.dispense')];
  const canReadPrescriptions = useCan('prescriptions.prescriptions.read');
  const [mayPick, canReadBatches] = [useCan('inventory.batches.override-fefo'), useCan('inventory.batches.read')];
  const { cart, stored } = useCart();
  const keyFor = useIdempotencyKey();
  const printing = useInvoicePrinting(branchId);
  const printsItself = useBranchSetting(branchId, 'AutoPrintReceipt', false);
  const search = useRef<PosSearchHandle>(null);
  const mounted = useRef(true);
  // The page of a prescription opens the POS with it.
  const [address, setAddress] = useSearchParams();
  const [dialog, setDialog] = useState<OpenDialog | null>(() => (canDispense && address.has('prescription') ? { kind: 'prescription', id: address.get('prescription') } : null));
  useEffect(() => {
    if (address.has('prescription')) setAddress({}, { replace: true });
  }, [address, setAddress]);
  const [message, setMessage] = useState<Message | null>(null);
  const [sending, setSending] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [completed, setCompleted] = useState<Sale | null>(null);

  const { pending, cardCharged } = cart;
  const locked = pending !== null;
  const { quote, keys, error: quoteError, current, failed, refetch } = useQuote(branchId, cart, !locked);
  const enforced = useBranchSetting(branchId, 'EnforcePrescriptionForRxOnly', true);
  const allergies = useAllergyCheck(branchId, cart, !locked);
  /** Known before the server answers (US-08-13-AC7); it decides again when the sale is recorded. */
  const lacksPrescription = (l: Cart['lines'][number]) => !l.prescription && (l.medicine.isControlled || (enforced && l.medicine.requiresPrescription));
  const dispensable = cart.lines.every((l) => !lacksPrescription(l) && (l.prescription?.rounding || excessOf(cart, l) === 0));
  const payable = !locked && current && quote !== undefined && quote.shortages.length === 0 && quote.requiredOverride === null && quote.warnings.length === 0 && dispensable && allergies.settled;

  const blocked = payable ? null : failed ? 'failed' : cart.lines.length > 0 && (!current || allergies.loading) ? 'calculating' : 'cart';

  useEffect(() => {
    mounted.current = true;
    return () => void (mounted.current = false);
  }, []);
  useEffect(() => {
    if (current && quote && quote.shortages.length > 0) changeCart(cartOf, (c) => learnStock(c, quote.shortages));
  }, [cartOf, current, quote]);
  // Also after a refused sale, which asks for the check again (US-07-15).
  const [chosenPatient, checkedPatient] = [cart.patient?.id, allergies.check?.patientId];
  useEffect(() => {
    if (locked || !chosenPatient || !checkedPatient || chosenPatient === checkedPatient) return;
    changeCart(cartOf, (c) => (c.patient?.id === chosenPatient ? setMergedPatient(c, checkedPatient) : c));
  }, [cartOf, locked, chosenPatient, checkedPatient]);
  // An approval lasts two minutes; afterwards the quote asks for a new one.
  const approvedUntil = cart.approval?.expiresAt;
  useEffect(() => {
    if (!approvedUntil || locked) return;
    const timer = setTimeout(() => void refetch(), Math.max(0, Date.parse(approvedUntil) - Date.now()) + 500);
    return () => clearTimeout(timer);
  }, [approvedUntil, locked, refetch]);

  /** Every change of the cart by the user. */
  const change = (edit: (cart: Cart) => Cart | { cart: Cart; notice?: CartNotice }) => {
    let notice: CartNotice | undefined;
    changeCart(cartOf, (c) => {
      if (c.pending) return c;
      const result = edit(c);
      if (!('cart' in result)) return result;
      notice = result.notice;
      return result.cart;
    });
    setMessage(notice ?? null);
    setFailure(null);
    setCompleted(null);
    return notice;
  };

  const scan = async (code: string) => {
    if (sending || locked || document.querySelector('dialog[open]')) {
      setMessage({ kind: 'scanIgnored' });
      return beep();
    }
    try {
      const medicine = await apiFetch<PosMedicine>(`${posPath(branchId)}/medicines/by-barcode/${encodeURIComponent(code)}`);
      if (mounted.current && change((c) => addMedicine(c, medicine))) beep();
    } catch (error) {
      if (!mounted.current) return;
      const unknown = hasCode(error, 'SALES.BARCODE_NOT_FOUND');
      setMessage(unknown ? { kind: 'unknownBarcode', code } : { kind: 'error', error });
      beep();
      if (unknown) search.current?.search(code);
    }
  };
  useScanner((code) => void scan(code));

  const complete = (payments: Payment[]) => {
    if (!payable || sending || !session) return;
    const body = { ...cartBody(cart), ...patientBody(cart, allergies.check), cashSessionId: session.id, discountReason: cart.discountReason || null, payments, expectedTotal: quote.totalAmount };
    void send(pendingSale(keyFor(body), body), false);
  };

  /**
   * Sends a sale. It is written down first, so that whatever happens to the answer, the page or the browser, the same sale is
   * repeated with the same key until the server says what became of it (US-06-14-AC7).
   */
  const send = async (sale: PendingSale, repeated: boolean) => {
    changeCart(cartOf, (c) => ({ ...c, pending: sale, cardCharged: false }));
    setSending(true);
    setFailure(null);
    try {
      const recorded = await apiFetch<Sale>(salesPath(branchId), { method: 'POST', body: sale.body, idempotencyKey: sale.key, signal: AbortSignal.timeout(TIMEOUT) });
      changeCart(cartOf, (c) => (c.pending?.key === sale.key ? newCart() : c));
      void queries.invalidateQueries({ queryKey: prescriptionsKey(branchId) }); // less remains to be dispensed
      if (!mounted.current) return;
      if (!session) return void navigate(`${salesPage(branchId)}/${recorded.id}`); // nothing more can be sold here
      setCompleted(recorded);
      setDialog(null);
      setMessage(null);
      if (printsItself && canRead) void printing.print(recorded.id);
    } catch (error) {
      setFailure(error);
      if (!isRefusal(error, repeated)) return setDialog(null);
      changeCart(cartOf, (c) => (c.pending?.key === sale.key ? { ...c, pending: null, cardCharged: paidByCard(sale) } : c));
      // The customer hears the new total and pays it here; anything else is settled in the cart.
      if (!hasCode(error, 'SALES.PRICE_MISMATCH')) setDialog(null);
      if (error instanceof ApiError && error.code.startsWith('SALES.CASH_SESSION')) void queries.invalidateQueries({ queryKey: cashKey(branchId) });
      void refetch();
      if (error instanceof ApiError && error.code.startsWith('PATIENTS.')) void allergies.refetch();
    } finally {
      setSending(false);
    }
  };

  const startAgain = () => {
    changeCart(cartOf, (c) => ({ ...newCart(), cardCharged: c.cardCharged })); // the card of a refused sale must still be reversed
    setFailure(null);
    setMessage(null);
  };

  // F2 search, F4 quantity of the last line, F8 discount, F9 payment.
  const shortcut = useRef<(key: string) => boolean>(() => false);
  useEffect(() => {
    shortcut.current = (key) => {
      if (document.querySelector('dialog[open]')) return ['F2', 'F4', 'F8', 'F9'].includes(key);
      if (key === 'F2') search.current?.focus();
      else if (key === 'F4') [...document.querySelectorAll<HTMLElement>('[data-quantity]')].at(-1)?.focus();
      else if (key === 'F8') {
        if (canDiscount && !locked && cart.lines.length > 0) setDialog({ kind: 'saleDiscount' });
      } else if (key === 'F9') {
        if (payable && !sending) setDialog({ kind: 'payment' });
      } else return false;
      return true;
    };
  });
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (!e.ctrlKey && !e.altKey && !e.metaKey && !e.shiftKey && shortcut.current(e.key)) e.preventDefault();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);
  // The next customer: straight back to the scanner.
  useEffect(() => {
    if (completed) search.current?.focus();
  }, [completed]);

  const refused = failed && quoteError instanceof ApiError ? quoteError.fieldErrors : {};
  const refusedSale = failure instanceof ApiError ? failure.fieldErrors : {}; // until the cart is changed
  const problemsOf = (index: number, medicine: PosMedicine) => {
    const codes = [...Object.entries(refused), ...Object.entries(refusedSale)].flatMap(([field, found]) => (field.startsWith(`lines[${index}].`) ? found : []));
    const short = current ? quote?.shortages.find((s) => s.cartLine === index) : undefined;
    const problems = [...new Set(codes)].map((code) => (code === 'INVENTORY.BATCH_NOT_SELLABLE' ? batchProblem() : code));
    return [...problems, ...(short ? [stockMessage({ ...medicine, sellableQuantity: short.sellable })] : [])];
  };
  /** Why the picked batch may not be sold, where the server says it. */
  const batchProblem = () => {
    const error = [failure, quoteError].find((e) => hasCode(e, 'INVENTORY.BATCH_NOT_SELLABLE')) as ApiError | undefined;
    const reason = String(error?.extensions.reason);
    return ['Expired', 'DoNotSellWindow', 'Quarantined'].includes(reason) ? t(`batch.notSellable.${reason}`) : 'INVENTORY.BATCH_NOT_SELLABLE';
  };
  const stockMessage = (m: PosMedicine) => (m.sellableQuantity > 0 ? t('onlyAvailable', { stock: stockText(m) }) : t('noneAvailable'));
  const ignored = message?.kind === 'scanIgnored' && <Alert tone="warning">{t('scanIgnored')}</Alert>;
  const close = () => {
    setDialog(null);
    setMessage(null);
  };
  const pickedLine = dialog?.kind === 'batch' ? cart.lines.find((l) => l.key === dialog.line) : undefined;
  const expired = pending !== null && isTooOld(pending);
  return (
    <>
      <div className="grid items-start gap-6 lg:grid-cols-[minmax(0,1fr)_20rem] print:hidden">
        <div className="min-w-0 space-y-4">
          {!stored && <Alert tone="warning">{t('notStored')}</Alert>}
          {!dialog && message && (
            <Alert tone={['limited', 'prescribed', 'scanIgnored'].includes(message.kind) ? 'warning' : 'danger'}>
              {message.kind === 'scanIgnored' && t('scanIgnored')}
              {(message.kind === 'tooManyLines' || message.kind === 'tooMany') && t(message.kind)}
              {(message.kind === 'limited' || message.kind === 'outOfStock') && (
                <>
                  <bdi>{nameOf(message.medicine).primary}</bdi>: {stockMessage(message.medicine)}
                  {message.kind === 'outOfStock' && <Alternatives branchId={branchId} medicineId={message.medicine.id} onPick={(medicine) => change((c) => addMedicine(c, medicine))} />}
                </>
              )}
              {message.kind === 'prescribed' && (
                <>
                  <bdi>{nameOf(message.medicine).primary}</bdi>: {t('onlyRemaining', { count: message.remaining, number: formatNumber(message.remaining, format) })}
                </>
              )}
              {message.kind === 'unknownBarcode' && (
                <div className="flex flex-wrap items-center gap-3">
                  <p>{t('unknownBarcode', { code: message.code })}</p>
                  {canLink && (
                    <Button variant="secondary" className="text-ink" onClick={() => setDialog({ kind: 'link', code: message.code })}>
                      {t('linkBarcode')}
                    </Button>
                  )}
                </div>
              )}
              {message.kind === 'error' && <ErrorText error={message.error} />}
            </Alert>
          )}
          <PosSearch ref={search} branchId={branchId} disabled={locked} onPick={(medicine) => change((c) => addMedicine(c, medicine))} />
          {canDispense && (
            <Button variant="secondary" disabled={locked} onClick={() => setDialog({ kind: 'prescription', id: null })}>
              {t('prescription.open')}
            </Button>
          )}
          {!locked && (
            <AllergyPanel
              branchId={branchId}
              cart={cart}
              allergies={allergies}
              onAcknowledged={(acknowledgements) => change((c) => ({ ...c, acknowledgements, allergyApproval: null }))}
              onApproved={(allergyApproval) => change((c) => ({ ...c, allergyApproval }))}
            />
          )}
          {pending && !sending && (
            <Alert tone="danger">
              <h2 className="font-semibold">{t('pending.title')}</h2>
              <p>{t(expired ? 'pending.expired' : 'pending.help', { total: formatMoney(pending.total, format), time: formatDateTime(pending.sentAt, format) })}</p>
              <div className="mt-3 flex flex-wrap gap-3">
                {!expired && (
                  <Button autoFocus onClick={() => void send(pending, true)}>
                    {t('pending.repeat')}
                  </Button>
                )}
                {canRead && (
                  <ButtonLink variant="secondary" to={salesPage(branchId)}>
                    {t('pending.history')}
                  </ButtonLink>
                )}
                <Button variant="danger" onClick={() => setDialog({ kind: 'giveUp' })}>
                  {t('pending.giveUp')}
                </Button>
              </div>
            </Alert>
          )}
          {!locked && dialog?.kind !== 'payment' && <ErrorAlert error={failure} />}
          {!locked && cardCharged && dialog?.kind !== 'payment' && <Alert tone="warning">{t('cardCharged')}</Alert>}
          {completed && (
            <section aria-label={t('completed.title')} className="rounded-md bg-accent-soft p-4">
              <p role="status" className="font-semibold">
                {t('completed.title')}{' '}
                {canRead ? (
                  <Link to={`${salesPage(branchId)}/${completed.id}`} className="underline">
                    <bdi dir="ltr">{completed.invoiceNumber}</bdi>
                  </Link>
                ) : (
                  <bdi dir="ltr">{completed.invoiceNumber}</bdi>
                )}
              </p>
              <dl className="mt-2 flex flex-wrap items-baseline gap-x-10 gap-y-2">
                <div>
                  <dt>{t('total')}</dt>
                  <dd className="text-2xl tabular-nums">
                    <bdi>{formatMoney(completed.totalAmount, format)}</bdi>
                  </dd>
                </div>
                <div>
                  <dt>{t('payment.change')}</dt>
                  <dd className="text-5xl font-semibold tabular-nums">
                    <bdi>{formatMoney(completed.changeAmount, format)}</bdi>
                  </dd>
                </div>
              </dl>
              {canRead && (
                <div className="mt-3 space-y-3">
                  <ErrorAlert error={printing.failure} />
                  <div className="flex flex-wrap gap-3">
                    <Button variant="secondary" busy={printing.busy} onClick={() => void printing.print(completed.id)}>
                      {t('completed.print')}
                    </Button>
                    {canReadPrescriptions && completed.lines.some((l) => l.prescription) && (
                      <ButtonLink variant="secondary" to={doseLabelsPage(branchId, completed.id)}>
                        {t('doseLabels:open')}
                      </ButtonLink>
                    )}
                  </div>
                </div>
              )}
            </section>
          )}
          <section aria-label={t('cart')} className="rounded-md border border-line bg-surface">
            {cart.lines.length === 0 ? (
              <p className="p-6 text-center text-muted">{t('emptyCart')}</p>
            ) : (
              <ol>
                {cart.lines.map((line, i) => (
                  <CartLineRow
                    key={line.key}
                    line={line}
                    number={i + 1}
                    parts={quote?.lines.filter((l) => keys[l.cartLine] === line.key) ?? []}
                    outdated={!current}
                    problems={problemsOf(i, line.medicine)}
                    disabled={locked}
                    lacksPrescription={lacksPrescription(line)}
                    excess={excessOf(cart, line)}
                    onRounding={(rounding) => change((c) => setRounding(c, line.key, rounding))}
                    onDiscount={canDiscount ? () => setDialog({ kind: 'lineDiscount', line: line.key }) : undefined}
                    onBatch={mayPick && canReadBatches ? () => setDialog({ kind: 'batch', line: line.key }) : undefined}
                    onQuantity={(quantity) => change((c) => setQuantity(c, line.key, quantity))}
                    onUnit={(unit) => change((c) => setUnit(c, line.key, unit))}
                    onRemove={() => {
                      change((c) => removeLine(c, line.key));
                      search.current?.focus();
                    }}
                    onDone={() => search.current?.focus()}
                  />
                ))}
              </ol>
            )}
          </section>
          <p className="text-sm text-muted">{t('shortcuts')}</p>
        </div>
        <div className="space-y-4 lg:sticky lg:top-4">
          <PatientPanel cart={cart} disabled={locked} onChange={(patient) => change((c) => setPatient(c, patient))} />
          <Totals
          cart={cart}
          quote={cart.lines.length > 0 ? quote : undefined}
          current={current}
          error={failed && !Object.keys(refused).some((f) => f.startsWith('lines[')) ? quoteError : null}
          payable={payable}
          busy={sending}
          onPay={() => setDialog({ kind: 'payment' })}
          onDiscount={canDiscount && !locked ? () => setDialog({ kind: 'saleDiscount' }) : undefined}
          onApproval={() => setDialog({ kind: 'approval' })}
          onClear={locked ? undefined : () => setDialog({ kind: 'clear' })}
          onRetry={() => void refetch()}
          />
        </div>
      </div>
      {dialog?.kind === 'payment' && (
        <PaymentDialog
          total={pending || quote ? Math.round((pending?.total ?? quote!.totalAmount) * 100) : null}
          blocked={blocked}
          quoteError={quoteError}
          onRetry={() => void refetch()}
          busy={sending}
          failure={failure}
          notice={
            <>
              {ignored}
              {cardCharged && <Alert tone="warning">{t('cardCharged')}</Alert>}
            </>
          }
          onPay={complete}
          onClose={close}
        />
      )}
      {dialog?.kind === 'saleDiscount' && (
        <DiscountDialog
          title={t('saleDiscount')}
          discount={cart.invoiceDiscount}
          reason={cart.discountReason}
          notice={ignored}
          onSave={(discount, reason) => change((c) => ({ ...c, invoiceDiscount: discount, discountReason: reason }))}
          onClose={close}
        />
      )}
      {dialog?.kind === 'lineDiscount' && (
        <DiscountDialog
          title={t('lineDiscount')}
          discount={cart.lines.find((l) => l.key === dialog.line)?.discount ?? null}
          reason={cart.discountReason}
          notice={ignored}
          onSave={(discount, reason) => change((c) => ({ ...setDiscount(c, dialog.line, discount), discountReason: reason }))}
          onClose={close}
        />
      )}
      {dialog?.kind === 'batch' && pickedLine && (
        <BatchDialog
          branchId={branchId}
          line={pickedLine}
          notice={ignored}
          onClose={close}
          onPick={(batch) => {
            setDialog(null);
            change((c) => setBatch(c, pickedLine.key, batch));
          }}
        />
      )}
      {dialog?.kind === 'approval' && quote?.requiredOverride && (
        <ApprovalDialog
          branchId={branchId}
          required={quote.requiredOverride}
          reason={cart.discountReason}
          notice={ignored}
          onApproved={(approval, reason) => change((c) => ({ ...c, approval, discountReason: reason }))}
          onClose={close}
        />
      )}
      {dialog?.kind === 'prescription' && (
        <PrescriptionDialog
          branchId={branchId}
          cart={cart}
          initial={dialog.id}
          onClose={close}
          onAdd={(patient, items) => {
            setDialog(null);
            change((c) => addPrescribed(c, patient, items));
          }}
        />
      )}
      {dialog?.kind === 'link' && <LinkBarcodeDialog code={dialog.code} notice={ignored} onClose={close} onLinked={() => {
        search.current?.search('');
        // The dialog is still open now, and a scan would be ignored.
        setTimeout(() => void scan(dialog.code));
      }} />}
      {dialog?.kind === 'clear' && (
        <ConfirmDialog title={t('clear')} confirmLabel={t('clear')} danger onClose={close} onConfirm={async () => startAgain()}>
          {ignored}
          <p>{t('clearHelp', { count: cart.lines.length, number: formatNumber(cart.lines.length, format) })}</p>
        </ConfirmDialog>
      )}
      {dialog?.kind === 'giveUp' && (
        <ConfirmDialog title={t('pending.giveUp')} confirmLabel={t('pending.giveUp')} danger onClose={close} onConfirm={async () => startAgain()}>
          <p>{t('pending.giveUpHelp')}</p>
          {pending && paidByCard(pending) && <p className="font-semibold">{t('pending.giveUpCard')}</p>}
        </ConfirmDialog>
      )}
      {printing.paper}
    </>
  );
}

function ErrorText({ error }: { error: unknown }) {
  const errorText = useErrorText();
  return <>{errorText(error)}</>;
}
