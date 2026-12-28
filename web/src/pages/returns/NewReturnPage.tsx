import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { ApiError, apiFetch, hasCode } from '../../api/client';
import { formatDate, formatMoney, formatNumber, toWesternDigits } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useDelayed } from '../../lib/useDelayed';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { control, TextAreaField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { OverrideDialog, type RequiredOverride } from '../../ui/OverrideDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { cashKey, cashPage, useOwnSession } from '../cash/cash';
import { isRefusal } from '../pos/pos';
import { useUnconfirmed } from '../pos/useUnconfirmed';
import { showExpiry } from '../receipts/receipts';
import { salesKey, salesPage, salesPath } from '../sales/sales';
import { RefundFields } from './RefundFields';
import { refundsOf, suggestedInput, returnsKey, returnsPage, returnsPath, type RefundInput, type Returnable, type ReturnQuote, type SalesReturn } from './returns';

/** Returns items of a sale (US-06-21 to US-06-23). */
export function NewReturnPage() {
  const { branchId, saleId } = useParams() as { branchId: string; saleId: string };
  return <NewReturn key={`${branchId}/${saleId}`} branchId={branchId} saleId={saleId} />;
}

function NewReturn({ branchId, saleId }: { branchId: string; saleId: string }) {
  const { t } = useTranslation('returns');
  const unconfirmed = useUnconfirmed('return', branchId, saleId);
  /** A return of an earlier visit waits. The sale is read afterwards: when that return was recorded, perhaps nothing is left of it. */
  const [resumed, setResumed] = useState(unconfirmed.waiting !== null);
  const [refusal, setRefusal] = useState<unknown>(null);
  const [round, setRound] = useState(0);
  const returnable = useQuery({ enabled: !resumed, queryKey: [...salesKey(branchId), 'returnable', saleId], queryFn: () => apiFetch<Returnable>(`${salesPath(branchId)}/${saleId}/returnable`), staleTime: 0, gcTime: 0 });
  return (
    <>
      <PageHeader title={t('new')} />
      {resumed ? (
        <ResumedReturn
          branchId={branchId}
          saleId={saleId}
          unconfirmed={unconfirmed}
          onRefused={(error) => {
            setRefusal(error);
            setResumed(false);
          }}
          onGiveUp={() => {
            unconfirmed.giveUp();
            setResumed(false);
          }}
        />
      ) : (
        <QueryView query={returnable}>
          {(data) => (
            <ReturnForm
              key={round}
              branchId={branchId}
              saleId={saleId}
              sale={data}
              unconfirmed={unconfirmed}
              refusal={refusal}
              onGiveUp={() => {
                unconfirmed.giveUp();
                setRefusal(null);
                setRound(round + 1); // nothing that was typed for it is left, so it is not sent again by mistake
                void returnable.refetch();
              }}
            />
          )}
        </QueryView>
      )}
    </>
  );
}

type Sending = ReturnType<typeof useUnconfirmed>;

/** Shows a return that the server has recorded. */
function useShowRecorded(branchId: string) {
  const navigate = useNavigate();
  const queries = useQueryClient();
  return async (created: SalesReturn) => {
    await Promise.all([salesKey(branchId), returnsKey(branchId), cashKey(branchId)].map((queryKey) => queries.invalidateQueries({ queryKey })));
    await navigate(`${returnsPage(branchId)}/${created.id}`, { state: { message: created.status === 'PendingApproval' ? 'waiting' : 'completed' } });
  };
}

/** A return that was sent before the page was loaded and whose result is not known. */
function ResumedReturn({ branchId, saleId, unconfirmed, onRefused, onGiveUp }: { branchId: string; saleId: string; unconfirmed: Sending; onRefused: (error: unknown) => void; onGiveUp: () => void }) {
  const { t } = useTranslation('returns');
  const showRecorded = useShowRecorded(branchId);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const repeat = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const sent = await unconfirmed.send<SalesReturn>(returnsPath(branchId));
      if (sent) await showRecorded(sent.answer);
    } catch (error) {
      if (isRefusal(error, true)) return onRefused(error);
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className="max-w-5xl space-y-4">
      <p>
        <Link to={`${salesPage(branchId)}/${saleId}`} className="text-accent underline">
          {t('ofInvoice')}
        </Link>
      </p>
      <UnknownResult unconfirmed={unconfirmed} busy={busy} failure={failure} onRepeat={() => void repeat()} onGiveUp={onGiveUp} />
    </div>
  );
}

/** It may only be sent again exactly as it was, or it could be refunded twice. */
function UnknownResult({ unconfirmed, busy, failure, onRepeat, onGiveUp }: { unconfirmed: Sending; busy: boolean; failure: unknown; onRepeat: () => void; onGiveUp: () => void }) {
  const { t } = useTranslation('returns');
  const [asking, setAsking] = useState(false);
  const { waiting, expired } = unconfirmed;
  const onCard = (waiting?.body as { refunds: { method: string }[] | null } | undefined)?.refunds?.some((r) => r.method === 'Card');
  return (
    <>
      <ErrorAlert error={failure} />
      <Alert tone="danger">
        <h2 className="font-semibold">{t('unknown.title')}</h2>
        <p>{t(expired ? 'unknown.expired' : 'unknown.help')}</p>
        <div className="mt-3 flex flex-wrap gap-3">
          {!expired && (
            <Button busy={busy} onClick={onRepeat}>
              {t('unknown.repeat')}
            </Button>
          )}
          <Button variant="danger" disabled={busy} onClick={() => setAsking(true)}>
            {t('unknown.giveUp')}
          </Button>
        </div>
      </Alert>
      {asking && (
        <ConfirmDialog title={t('unknown.giveUp')} confirmLabel={t('unknown.giveUp')} danger onClose={() => setAsking(false)} onConfirm={async () => onGiveUp()}>
          <p>{t('unknown.giveUpHelp')}</p>
          {onCard && <p className="font-semibold">{t('unknown.giveUpCard')}</p>}
        </ConfirmDialog>
      )}
    </>
  );
}

type Asking = { kind: 'approval' | 'method'; required: RequiredOverride };

interface FormProps {
  branchId: string;
  saleId: string;
  sale: Returnable;
  unconfirmed: Sending;
  /** Why the server refused the return of an earlier visit. */
  refusal: unknown;
  onGiveUp: () => void;
}

function ReturnForm({ branchId, saleId, sale, unconfirmed, refusal, onGiveUp }: FormProps) {
  const { t } = useTranslation('returns');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const showRecorded = useShowRecorded(branchId);
  const session = useOwnSession(branchId);
  const nameOf = useMedicineNames();
  const [quantities, setQuantities] = useState<Record<string, string>>({});
  const [reason, setReason] = useState('');
  const [overrideReason, setOverrideReason] = useState('');
  /** Null until the suggestion of the server is changed. */
  const [refund, setRefund] = useState<RefundInput | null>(null);
  const [asking, setAsking] = useState<Asking | null>(null);
  const [approvals, setApprovals] = useState<{ approval?: string; method?: string }>({});
  const [checked, setChecked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(refusal);

  const rows = sale.lines.flatMap((l) => l.batches.map((b) => ({ ...l, ...b, id: b.allocationId })));
  const wrong = (row: (typeof rows)[number]) => {
    const typed = quantities[row.id] ?? '';
    return typed !== '' && !(/^\d{1,6}$/.test(typed) && Number(typed) <= row.returnableQuantityBaseUnits);
  };
  const lines = rows.filter((r) => Number(quantities[r.id] ?? 0) > 0).map((r) => ({ saleLineId: r.saleLineId, allocationId: r.allocationId, quantityBaseUnits: Number(quantities[r.id]) }));
  const wanted = JSON.stringify(lines);
  const sent = useDelayed(wanted, 200);
  const ready = lines.length > 0 && !rows.some(wrong);
  const quote = useQuery({
    queryKey: [...returnsKey(branchId), 'quote', saleId, sent],
    queryFn: () => apiFetch<ReturnQuote>(`${salesPath(branchId)}/${saleId}/return-quote`, { method: 'POST', body: { lines: JSON.parse(sent) as unknown } }),
    enabled: ready && sent !== '[]',
    placeholderData: keepPreviousData,
    staleTime: 0,
    gcTime: 0,
  });
  const current = ready && sent === wanted && quote.data !== undefined && !quote.isPlaceholderData && !quote.isFetching;
  const q = ready ? quote.data : undefined;
  const total = Math.round((q?.refundTotal ?? 0) * 100);
  const suggested = suggestedInput(q?.refunds ?? []);
  const cards = q?.refundableCards ?? [];
  const refunds = refundsOf(total, refund ?? suggested, cards);
  const needsApproval = (q?.approvalReasons.length ?? 0) > 0;
  /** The refund alone does not explain an approval when earlier returns count too. */
  const others = q && q.otherReturnsTotal > 0 && q.approvalReasons.includes('AmountAboveThreshold') ? formatMoney(q.otherReturnsTotal, format) : null;
  const late = q?.approvalReasons.includes('OutsideWindow') ?? false;
  const reasonError = reason.trim().length < 5 ? 'SALES.NOTE_INVALID' : undefined;
  const overrideError = late && overrideReason.trim().length < 10 ? 'SALES.REASON_REQUIRED' : undefined;

  /** Without `approval` a return that needs one is only saved, for a manager to decide. */
  const send = async (granted: typeof approvals, waits = false) => {
    setChecked(true);
    if (!current || reasonError || overrideError || (!waits && refunds === null)) return;
    const body = {
      saleId, cashSessionId: waits ? null : session.data?.id, lines, reason: reason.trim(), overrideReason: late ? overrideReason.trim() : null, refunds: waits ? null : refunds,
      approvalOverrideId: granted.approval ?? null, refundMethodOverrideId: granted.method ?? null,
    };
    await post(granted, body);
  };
  /** Without `body` the return that waits is sent again. */
  const post = async (granted: typeof approvals, body?: unknown) => {
    setBusy(true);
    setFailure(null);
    try {
      const sent = await unconfirmed.send<SalesReturn>(returnsPath(branchId), body);
      if (sent) await showRecorded(sent.answer);
    } catch (error) {
      if (!isRefusal(error, body === undefined)) return setFailure(error);
      const required = error instanceof ApiError ? (error.extensions.requiredOverride as RequiredOverride | undefined) : undefined;
      if (hasCode(error, 'SALES.REFUND_METHOD_NOT_ALLOWED') && required && !granted.method) return setAsking({ kind: 'method', required });
      if (hasCode(error, 'SALES.OVERRIDE_INVALID')) setApprovals({}); // used up or too old: ask again
      setFailure(error);
      // Somebody else can have returned something meanwhile: then other quantities are left and an approval needs another hash.
      void queries.invalidateQueries({ queryKey: [...salesKey(branchId), 'returnable', saleId] });
      void quote.refetch();
    } finally {
      setBusy(false);
    }
  };
  const change = (id: string, text: string) => {
    setQuantities({ ...quantities, [id]: toWesternDigits(text).trim() });
    setRefund(null);
    setApprovals({});
    setFailure(null);
  };
  const complete = () => {
    setChecked(true);
    if (reasonError || overrideError || refunds === null || !q) return;
    if (needsApproval && !approvals.approval && q.requiredOverride) return setAsking({ kind: 'approval', required: q.requiredOverride });
    void send(approvals);
  };
  const invoice = (
    <p className="mb-4">
      {t('ofInvoice')}{' '}
      <Link to={`${salesPage(branchId)}/${saleId}`} className="text-accent underline">
        <bdi dir="ltr">{sale.invoiceNumber}</bdi>
      </Link>
    </p>
  );
  if (unconfirmed.waiting) {
    return (
      <div className="max-w-5xl space-y-4">
        {invoice}
        <UnknownResult unconfirmed={unconfirmed} busy={busy} failure={failure} onRepeat={() => void post(approvals)} onGiveUp={onGiveUp} />
      </div>
    );
  }
  return (
    <div className="max-w-5xl">
      {invoice}
      {sale.outOfWindow && (
        <div className="mb-4">
          <Alert tone="warning">{t('late', { date: formatDate(sale.returnableUntil, format) })}</Alert>
        </div>
      )}
      <Section title={t('choose')}>
        <DataTable
          caption={t('choose')}
          rows={rows}
          empty={t('nothing')}
          columns={[
            { header: t('medicine'), cell: (r) => <MedicineName medicine={{ tradeNameEn: r.medicineNameEn, tradeNameAr: r.medicineNameAr }} /> },
            {
              header: t('batch'),
              cell: (r) => (
                <>
                  <bdi dir="ltr">{r.batchNumber}</bdi> · <bdi dir="ltr">{showExpiry(r.expiryDate)}</bdi>
                </>
              ),
            },
            {
              header: t('returnable'),
              cell: (r) => (
                <>
                  <bdi>{formatNumber(r.returnableQuantityBaseUnits, format)}</bdi> <bdi>{localName({ nameEn: r.baseUnitNameEn, nameAr: r.baseUnitNameAr }, format.language)}</bdi>
                </>
              ),
            },
            {
              header: t('quantity'),
              cell: (r) => (
                <>
                  <input
                    aria-label={t('quantityOf', { name: nameOf({ tradeNameEn: r.medicineNameEn, tradeNameAr: r.medicineNameAr }).primary, batch: r.batchNumber })}
                    aria-invalid={wrong(r) || undefined}
                    dir="ltr"
                    inputMode="numeric"
                    autoComplete="off"
                    maxLength={6}
                    disabled={r.returnableQuantityBaseUnits === 0 || busy}
                    className={`${control} w-24!`}
                    value={quantities[r.id] ?? ''}
                    onChange={(e) => change(r.id, e.target.value)}
                  />
                  {wrong(r) && (
                    <p role="alert" className="mt-1 text-sm text-danger">
                      {t('tooMany')}
                    </p>
                  )}
                </>
              ),
            },
          ]}
        />
      </Section>
      {!q && <ErrorAlert error={failure} />}
      <ErrorAlert error={ready ? quote.error : null} />
      {q && (
        <div className={`space-y-4 ${current ? '' : 'opacity-60'}`}>
          <p className="flex items-baseline gap-3">
            <span>{t('refundTotal')}</span>
            <strong role="status" className="text-3xl tabular-nums">
              <bdi>{formatMoney(q.refundTotal, format)}</bdi>
            </strong>
          </p>
          <TextAreaField label={t('reason')} maxLength={250} error={checked ? reasonError : undefined} value={reason} onChange={(e) => setReason(e.target.value)} />
          {late && <TextAreaField label={t('overrideReason')} maxLength={250} error={checked ? overrideError : undefined} value={overrideReason} onChange={(e) => setOverrideReason(e.target.value)} />}
          {needsApproval && (
            <Alert tone="warning">
              <p>{t('approvalNeeded')}</p>
              <ul className="list-disc ps-6">
                {q.approvalReasons.map((r) => (
                  <li key={r}>{r === 'AmountAboveThreshold' && others ? t('aboveWithOthers', { amount: others }) : t(`approvalReasons.${r}`)}</li>
                ))}
              </ul>
            </Alert>
          )}
          <ErrorAlert error={session.error} />
          {session.data === null ? (
            <Alert tone="warning">
              <p>{t('noSession')}</p>
              <p className="mt-3 text-ink">
                <ButtonLink to={cashPage(branchId)} variant="secondary">
                  {t('openSession')}
                </ButtonLink>
              </p>
            </Alert>
          ) : (
            <RefundFields total={total} cards={cards} value={refund ?? suggested} checked={checked} onChange={setRefund} />
          )}
          <ErrorAlert error={failure} />
          <div className="flex flex-wrap gap-3">
            {session.data && (
              <Button busy={busy} disabled={!current} onClick={complete}>
                {t(needsApproval ? 'approveNow' : 'complete')}
              </Button>
            )}
            {needsApproval && (
              <Button variant="secondary" busy={busy} disabled={!current} onClick={() => void send({}, true)}>
                {t('sendForApproval')}
              </Button>
            )}
          </div>
        </div>
      )}
      {asking && (
        <OverrideDialog
          branchId={branchId}
          title={t('managerApproval')}
          required={asking.required}
          onClose={() => setAsking(null)}
          onApproved={(granted) => {
            const next = { ...approvals, [asking.kind]: granted.overrideId };
            setApprovals(next);
            setAsking(null);
            void send(next);
          }}
        >
          <p>{t(asking.kind === 'approval' ? 'approvalHelp' : 'methodHelp', { amount: formatMoney(total / 100, format) })}</p>
          {asking.kind === 'approval' && others && <p>{t('approvalOthers', { amount: others })}</p>}
        </OverrideDialog>
      )}
    </div>
  );
}
