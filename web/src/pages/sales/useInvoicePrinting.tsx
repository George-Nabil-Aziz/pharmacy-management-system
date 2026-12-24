import { useEffect, useRef, useState } from 'react';
import { apiFetch } from '../../api/client';
import { loadTexts } from '../../i18n';
import { printPage } from '../../lib/print';
import { InvoicePaper } from './InvoicePaper';
import { salesPath, type Invoice } from './sales';

/** Missing values come from the settings of the branch. */
export type PrintChoice = Partial<Pick<Invoice, 'format' | 'language'>>;

/**
 * Prints invoices. Each print is recorded and numbered by the server (US-06-17); trying again after a failure is the same
 * print. Put `paper` on the page: only the printer sees it. The rest of the page needs `print:hidden`.
 */
export function useInvoicePrinting(branchId: string) {
  const [invoice, setInvoice] = useState<Invoice | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const attempt = useRef<{ request: string; key: string } | null>(null);

  const print = async (saleId: string, choice: PrintChoice = {}): Promise<boolean> => {
    const request = JSON.stringify([saleId, choice]);
    if (attempt.current?.request !== request) attempt.current = { request, key: crypto.randomUUID() };
    setBusy(true);
    setFailure(null);
    try {
      const printed = await apiFetch<Invoice>(`${salesPath(branchId)}/${saleId}/prints`, { method: 'POST', body: choice, idempotencyKey: attempt.current.key });
      attempt.current = null;
      await loadTexts(printed.language, 'invoice');
      setInvoice(printed);
      return true;
    } catch (error) {
      setFailure(error);
      return false;
    } finally {
      setBusy(false);
    }
  };

  useEffect(() => {
    if (invoice) printPage(invoice.format);
  }, [invoice]);

  return { print, busy, failure, paper: invoice && <InvoicePaper invoice={invoice} /> };
}
