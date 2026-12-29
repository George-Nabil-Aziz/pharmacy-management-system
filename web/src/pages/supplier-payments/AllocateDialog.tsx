import { useQuery } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { QueryView } from '../../ui/QueryView';
import { useTypedValues } from '../../ui/useTypedValues';
import { AllocationTable } from './AllocationTable';
import { openInvoicesPath, paymentsKey, paymentsPath, proposal, readAllocations, type OpenInvoices, type Payment, type Typed } from './payments';

/** Uses what is left of a payment for open invoices (US-05-19). */
export function AllocateDialog({ branchId, payment, onAllocated, onClose }: { branchId: string; payment: Payment; onAllocated: (payment: Payment) => void; onClose: () => void }) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const keyFor = useIdempotencyKey();
  /** Null while the proposal of the server is used. */
  const [typed, setTyped] = useState<Typed | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const open = useQuery({
    queryKey: [...paymentsKey(branchId), 'open', payment.supplier.id, payment.unallocatedAmount],
    queryFn: () => apiFetch<OpenInvoices>(withQuery(openInvoicesPath(branchId, payment.supplier.id), { amount: payment.unallocatedAmount })),
    staleTime: 0,
    gcTime: 0,
  });
  const allocated = open.data && readAllocations(open.data.items, typed ?? proposal(open.data.items));
  const available = Math.round(payment.unallocatedAmount * 100);
  const tooMuch = allocated !== undefined && allocated.total > available;
  const ready = allocated !== undefined && allocated.body.length > 0 && !tooMuch && Object.keys(allocated.errors).length === 0;
  const values = useTypedValues(onClose, busy);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!ready) return;
    setBusy(true);
    setFailure(null);
    const body = { allocations: allocated.body };
    try {
      onAllocated(await apiFetch<Payment>(`${paymentsPath(branchId)}/${payment.id}/allocations`, { method: 'POST', body, idempotencyKey: keyFor(body) }));
    } catch (error) {
      setFailure(error);
      setBusy(false);
      void open.refetch();
    }
  };
  return (
    <Dialog title={t('allocate')} onClose={onClose} mayClose={values.mayClose} wide>
      <form onSubmit={(e) => void submit(e)} noValidate className="space-y-4" {...values.formProps}>
        <ErrorAlert error={failure} />
        <p>{t('available', { amount: formatMoney(payment.unallocatedAmount, format) })}</p>
        <QueryView query={open}>
          {(data) => (
            <>
              <AllocationTable invoices={data.items} typed={typed ?? proposal(data.items)} errors={allocated!.errors} onChange={setTyped} />
              {data.items.length > 0 && (
                <p role="status">
                  {t('allocated')} <bdi className="font-semibold">{formatMoney(allocated!.total / 100, format)}</bdi>
                </p>
              )}
              {tooMuch && <ErrorAlert error="PROCUREMENT.ALLOCATION_EXCEEDS_PAYMENT" />}
            </>
          )}
        </QueryView>
        <DialogActions>
          <Button variant="secondary" onClick={values.close}>
            {t('common:cancel')}
          </Button>
          <Button type="submit" busy={busy} disabled={!ready}>
            {t('allocate')}
          </Button>
        </DialogActions>
      </form>
      {values.question}
    </Dialog>
  );
}
