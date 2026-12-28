import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { dayIn, formatDate, formatMoney, toWesternDigits } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useDelayed } from '../../lib/useDelayed';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { isRefusal, piastres } from '../pos/pos';
import { useUnconfirmed } from '../pos/useUnconfirmed';
import { Owed } from '../suppliers/Owed';
import { SUPPLIERS, supplierChoices } from '../suppliers/suppliers';
import { AllocationTable } from './AllocationTable';
import { METHODS, openInvoicesPath, paymentBody, paymentSchema, paymentsKey, paymentsPage, paymentsPath, proposal, readAllocations, type OpenInvoices, type Payment, type PaymentValues, type Typed } from './payments';

/** Records a payment to a supplier (US-05-18). */
export function NewPaymentPage() {
  const { t } = useTranslation('supplierPayments');
  const { branchId } = useParams() as { branchId: string };
  const [round, setRound] = useState(0);
  return (
    <>
      <PageHeader title={t('new')} />
      {/* After giving up nothing that was typed is left, so it is not sent again by mistake. */}
      <NewPayment key={`${branchId}/${round}`} branchId={branchId} onGivenUp={() => setRound(round + 1)} />
    </>
  );
}

const EMPTY: PaymentValues = { paymentDate: '', method: 'Cash', amount: '', bankReference: '', chequeNumber: '', chequeBankName: '', chequeDueDate: '', notes: '' };

type Sending = ReturnType<typeof useUnconfirmed>;

function NewPayment({ branchId, onGivenUp }: { branchId: string; onGivenUp: () => void }) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const unconfirmed = useUnconfirmed('supplier-payment', branchId, 'new');
  const { waiting } = unconfirmed;
  const { get } = useUrlFilters();
  const supplierId = get('supplierId');
  /** Null while the proposal of the server is used. It belongs to one supplier. */
  const [own, setOwn] = useState<{ supplierId: string; typed: Typed } | null>(null);
  const [amountText, setAmountText] = useState('');
  const [checked, setChecked] = useState(false);
  const [repeatFailure, setRepeatFailure] = useState<unknown>(null);
  const unsaved = useRef(false);

  const amount = piastres(toWesternDigits(amountText));
  const wanted = amount ? String(amount / 100) : '';
  const asked = useDelayed(wanted);
  const open = useQuery({
    queryKey: [...paymentsKey(branchId), 'open', supplierId, asked],
    queryFn: () => apiFetch<OpenInvoices>(withQuery(openInvoicesPath(branchId, supplierId), { amount: asked })),
    enabled: supplierId !== '',
    placeholderData: (shown, query) => (query?.queryKey.at(-2) === supplierId ? shown : undefined),
    staleTime: 0,
    gcTime: 0,
  });
  const typed = own?.supplierId === supplierId ? own.typed : null;
  const current = typed !== null || (asked === wanted && !open.isPlaceholderData);
  const allocated = open.data && readAllocations(open.data.items, typed ?? proposal(open.data.items));
  const tooMuch = allocated !== undefined && amount !== null && allocated.total > amount;
  const problem = tooMuch || (allocated !== undefined && Object.keys(allocated.errors).length > 0);
  const money = (value: number) => <bdi>{formatMoney(value / 100, format)}</bdi>;

  const show = async (payment: Payment) => {
    unsaved.current = false;
    void queries.invalidateQueries({ queryKey: [...SUPPLIERS, 'ledger'] });
    void queries.invalidateQueries({ queryKey: [...paymentsKey(branchId), 'list'] });
    await navigate(`${paymentsPage(branchId)}/${payment.id}`, { replace: true, state: { message: 'recorded' } });
  };

  const { form, field, onSubmit, failure, busy } = useApiForm(paymentSchema, { ...EMPTY, paymentDate: dayIn(format.timeZone) }, async (values) => {
    setRepeatFailure(null);
    if (!supplierId || !allocated || problem) return;
    try {
      const sent = await unconfirmed.send<Payment>(paymentsPath(branchId), { supplierId, ...paymentBody(values), allocations: allocated.body });
      if (sent) await show(sent.answer);
    } catch (error) {
      void open.refetch(); // somebody else can have paid an invoice meanwhile
      throw error;
    }
  });
  const method = form.watch('method');
  const amountField = field('amount');

  const dirty = form.formState.isDirty || typed !== null;
  useEffect(() => {
    unsaved.current = dirty && !waiting; // what was sent is kept, and is there again on the next visit
  }, [dirty, waiting]);

  return (
    <div className="max-w-5xl">
      <UnsavedWarning unsaved={unsaved} />
      {waiting && (
        <UnknownResult
          unconfirmed={unconfirmed}
          onRepeat={async () => {
            try {
              const sent = await unconfirmed.send<Payment>(paymentsPath(branchId));
              if (sent) await show(sent.answer);
            } catch (error) {
              if (!isRefusal(error, true)) throw error;
              setRepeatFailure(error);
            }
          }}
          onGiveUp={() => {
            unconfirmed.giveUp();
            onGivenUp();
          }}
        />
      )}
      <form
        noValidate
        className={waiting ? 'hidden' : 'space-y-6'}
        onSubmit={(e) => {
          setChecked(true);
          void onSubmit(e);
        }}
      >
        <ErrorAlert error={failure ?? repeatFailure} />
        <div className="grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
          <div>
            <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />
            {checked && !supplierId && (
              <p role="alert" className="mt-1 text-sm text-danger">
                {t('chooseSupplier')}
              </p>
            )}
          </div>
          <TextField
            label={t('amountInput', { currency: format.currency })}
            dir="ltr"
            inputMode="decimal"
            autoComplete="off"
            {...amountField}
            onChange={(e) => {
              setAmountText(e.target.value);
              void amountField.onChange(e);
            }}
          />
          <TextField label={t('paymentDate')} type="date" max={dayIn(format.timeZone)} {...field('paymentDate')} />
          <SelectField label={t('method')} hint={method === 'Cash' ? t('cashHint') : undefined} {...field('method')}>
            {METHODS.map((m) => (
              <option key={m} value={m}>
                {t(`methods.${m}`)}
              </option>
            ))}
          </SelectField>
          {method === 'BankTransfer' && <TextField label={t('bankReference')} dir="ltr" autoComplete="off" maxLength={100} {...field('bankReference')} />}
          {method === 'Cheque' && (
            <>
              <TextField label={t('chequeNumber')} dir="ltr" autoComplete="off" maxLength={30} {...field('chequeNumber')} />
              <TextField label={t('chequeBankName')} dir="auto" autoComplete="off" maxLength={100} {...field('chequeBankName')} />
              <TextField label={t('chequeDueDate')} type="date" {...field('chequeDueDate')} />
            </>
          )}
        </div>
        <TextAreaField label={t('notes')} maxLength={1000} {...field('notes')} />
        {supplierId && (
          <QueryView query={open}>
            {(data) => (
              <Section
                title={t('invoices')}
                actions={
                  typed !== null && (
                    <Button variant="secondary" onClick={() => setOwn(null)}>
                      {t('oldestFirst')}
                    </Button>
                  )
                }
              >
                <p className="mb-3">
                  {t('account')} <Owed value={data.balance} />
                  {data.unallocatedPayments > 0 && <span className="block text-muted">{t('earlierCredit', { amount: formatMoney(data.unallocatedPayments, format) })}</span>}
                </p>
                <p className="mb-3 text-muted">{t(typed === null ? 'proposed' : 'changed')}</p>
                <AllocationTable invoices={data.items} typed={typed ?? proposal(data.items)} errors={allocated!.errors} onChange={(next) => setOwn({ supplierId, typed: next })} />
                {amount !== null && (
                  <dl role="status" className={`mt-4 flex flex-wrap gap-x-8 gap-y-2 ${current ? '' : 'opacity-60'}`}>
                    <div>
                      <dt className="text-sm text-muted">{t('allocated')}</dt>
                      <dd className="font-semibold">{money(allocated!.total)}</dd>
                    </div>
                    {!tooMuch && (
                      <div>
                        <dt className="text-sm text-muted">{t('staysCredit')}</dt>
                        <dd className="font-semibold">{money(amount - allocated!.total)}</dd>
                      </div>
                    )}
                  </dl>
                )}
                {tooMuch && (
                  <div className="mt-3">
                    <ErrorAlert error="PROCUREMENT.ALLOCATION_EXCEEDS_PAYMENT" />
                  </div>
                )}
              </Section>
            )}
          </QueryView>
        )}
        <div className="flex flex-wrap gap-3">
          <Button type="submit" busy={busy} disabled={supplierId !== '' && (!current || !open.data)}>
            {t('record')}
          </Button>
          <ButtonLink to={paymentsPage(branchId)} variant="secondary">
            {t('common:cancel')}
          </ButtonLink>
        </div>
      </form>
    </div>
  );
}

/** A payment whose answer never came: it may only be sent again exactly as it was, or it could be recorded twice. */
function UnknownResult({ unconfirmed, onRepeat, onGiveUp }: { unconfirmed: Sending; onRepeat: () => Promise<void>; onGiveUp: () => void }) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [asking, setAsking] = useState(false);
  const { waiting, expired } = unconfirmed;
  const sent = waiting?.body as { supplierId: string; paymentDate: string; method: string; amount: string };
  const choices = supplierChoices(format.language, '');
  const supplier = useQuery({ queryKey: [...choices.queryKey, 'name', sent.supplierId], queryFn: () => choices.load(sent.supplierId) });
  const repeat = async () => {
    setBusy(true);
    setFailure(null);
    try {
      await onRepeat();
    } catch (error) {
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className="space-y-4">
      <ErrorAlert error={failure} />
      <Alert tone="danger">
        <h2 className="font-semibold">{t('unknown.title')}</h2>
        <p>{t(expired ? 'unknown.expired' : 'unknown.help')}</p>
      </Alert>
      <Facts
        items={[
          { label: t('supplier'), value: <bdi>{supplier.data}</bdi> },
          { label: t('amount'), value: <bdi>{formatMoney(Number(sent.amount), format)}</bdi> },
          { label: t('paymentDate'), value: <bdi>{formatDate(sent.paymentDate, format)}</bdi> },
          { label: t('method'), value: t(`methods.${sent.method}`) },
        ]}
      />
      <div className="flex flex-wrap gap-3">
        {!expired && (
          <Button busy={busy} onClick={() => void repeat()}>
            {t('unknown.repeat')}
          </Button>
        )}
        <Button variant="danger" disabled={busy} onClick={() => setAsking(true)}>
          {t('unknown.giveUp')}
        </Button>
      </div>
      {asking && (
        <ConfirmDialog title={t('unknown.giveUp')} confirmLabel={t('unknown.giveUp')} danger onClose={() => setAsking(false)} onConfirm={async () => onGiveUp()}>
          <p>{t('unknown.giveUpHelp')}</p>
        </ConfirmDialog>
      )}
    </div>
  );
}
