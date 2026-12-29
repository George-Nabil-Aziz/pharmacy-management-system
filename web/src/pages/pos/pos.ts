import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch, apiFetchWithEtag } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useDelayed } from '../../lib/useDelayed';
import { useFormatSettings, type Setting } from '../../lib/useFormatSettings';
import type { Cart, Discount, PendingSale, PosMedicine, Unit } from '../../stores/cart';

export interface QuoteLine {
  /** Index of the line that was sent; one line gives several when its batches have different prices. */
  cartLine: number;
  unit: Unit;
  quantity: number;
  unitPrice: number;
  grossAmount: number;
  lineDiscountAmount: number;
  totalAmount: number;
}

export interface Quote {
  pricesIncludeTax: boolean;
  lines: QuoteLine[];
  grossAmount: number;
  lineDiscountTotal: number;
  invoiceDiscountAmount: number;
  netAmount: number;
  taxAmount: number;
  totalAmount: number;
  discountPercent: number;
  discountLimitPercent: number;
  /** Set while the discount needs the approval of a manager. */
  requiredOverride: { permission: string; contextType: string; approvedDiscountPercent: number; contextHash: string | null } | null;
  warnings: string[];
  shortages: { cartLine: number; medicineId: string; requested: number; sellable: number }[];
}

export interface Payment {
  method: 'Cash' | 'Card';
  amount?: string;
  tenderedAmount?: string;
  terminalReference?: string;
  cardLast4?: string | null;
}

export const posPath = (branchId: string) => `/branches/${branchId}/pos`;
export const posKey = (branchId: string) => [['branch', branchId], 'pos'];

const discountBody = (d: Discount | null) => (d ? { type: d.type, value: d.value } : null);

/** The cart as both the quote and the sale send it. */
export const cartBody = (cart: Cart) => ({
  cartId: cart.id,
  lines: cart.lines.map((l) => ({
    medicineId: l.medicine.id,
    unit: l.unit,
    quantity: l.quantity,
    discount: discountBody(l.discount),
    ...(l.prescription && { prescriptionItemId: l.prescription.itemId, roundingReason: l.prescription.rounding ? 'PackRounding' : null }),
    ...(l.batch && { explicitBatchId: l.batch.id, batchReason: l.batch.reason }),
  })),
  invoiceDiscount: discountBody(cart.invoiceDiscount),
  overrideId: cart.approval?.overrideId ?? null,
  approvedDiscountPercent: cart.approval?.percent ?? null,
});

/**
 * The amounts of the cart from the server, asked for again whenever the cart rests for a moment. All money comes from there
 * (FR-06-012). `current` is false while the shown amounts belong to an earlier state of the cart.
 */
export function useQuote(branchId: string, cart: Cart, enabled: boolean) {
  const wanted = JSON.stringify([cartBody(cart), cart.lines.map((l) => l.key)]);
  const sent = useDelayed(wanted, 200);
  const query = useQuery({
    queryKey: [...posKey(branchId), 'quote', sent],
    queryFn: async () => {
      const [body, keys] = JSON.parse(sent) as [unknown, string[]];
      return { quote: await apiFetch<Quote>(`${posPath(branchId)}/quote`, { method: 'POST', body }), keys };
    },
    enabled: enabled && cart.lines.length > 0 && (JSON.parse(sent) as [unknown, string[]])[1].length > 0,
    placeholderData: keepPreviousData,
    staleTime: 0,
    gcTime: 0,
  });
  const settled = sent === wanted && !query.isPlaceholderData && !query.isFetching;
  return { quote: query.data?.quote, keys: query.data?.keys ?? [], error: query.error, current: settled && query.isSuccess, failed: settled && query.isError, refetch: query.refetch };
}

/** The server forgets a key after a day; from then on repeating the sale could record it twice. */
const REPEATABLE_FOR = 23 * 3_600_000;

export const pendingSale = (key: string, body: { expectedTotal: number }): PendingSale => ({ key, body, total: body.expectedTotal, sentAt: new Date().toISOString() });
export const isTooOld = (sale: Pick<PendingSale, 'sentAt'>) => Date.now() - Date.parse(sale.sentAt) > REPEATABLE_FOR;

/**
 * True when the server surely did not record the sale. A lost connection, a gateway error or an internal error leave that
 * open. After such a result (`repeated`) also an answer that came before the sale was looked up says nothing.
 */
export function isRefusal(error: unknown, repeated: boolean): boolean {
  if (!(error instanceof ApiError)) return false;
  if (error.status === 503 && !repeated) return ['COMMON.LOCK_TIMEOUT', 'COMMON.TRANSIENT_CONFLICT', 'PATIENTS.ACCESS_LOG_UNAVAILABLE'].includes(error.code);
  if (error.status < 400 || error.status >= 500 || error.code === 'COMMON.UNEXPECTED_RESPONSE') return false;
  return !repeated || !(error.status === 401 || error.status === 429 || error.code.startsWith('IDENTITY.') || error.code.startsWith('ORG.') || error.code === 'COMMON.IDEMPOTENCY_KEY_REUSED');
}

/** An amount of money as whole piastres; null when it is none. */
export function piastres(text: string): number | null {
  const match = /^(\d{1,9})(?:\.(\d{1,2}))?$/.exec(text.trim());
  return match ? Number(match[1]) * 100 + Number((match[2] ?? '').padEnd(2, '0')) : null;
}

/** A card payment as it is typed. */
export interface CardInput {
  amount: string;
  reference: string;
  last4: string;
}

/** What the payments make of the total. Amounts in piastres, so that they stay whole numbers. */
export function settle(total: number, tendered: string, cards: CardInput[]) {
  const cardAmounts = cards.map((c) => piastres(c.amount));
  const cash = tendered.trim() === '' ? 0 : piastres(tendered);
  const due = total - cardAmounts.reduce<number>((sum, a) => sum + (a ?? 0), 0);
  const change = (cash ?? 0) - due;
  const incomplete = cards.some((c, i) => !cardAmounts[i] || !/^[A-Za-z0-9]{4,40}$/.test(c.reference) || !/^(\d{4})?$/.test(c.last4));
  const problem =
    cash === null || cardAmounts.includes(null) ? 'SALES.AMOUNT_INVALID'
    : due < 0 ? 'SALES.PAYMENT_EXCEEDS_TOTAL'
    : due === 0 && cash > 0 ? 'SALES.PAYMENT_NOT_NEEDED'
    : null;
  return { due, change, problem, ready: problem === null && !incomplete && change >= 0 };
}

/** A setting of the branch; every signed-in user may read them. */
export function useBranchSetting<T>(branchId: string, key: string, fallback: T): T {
  const settings = useQuery({ queryKey: [['branch', branchId], 'settings'], queryFn: () => apiFetchWithEtag<{ items: Setting[] }>(`/branches/${branchId}/settings`) });
  return (settings.data?.data.items.find((i) => i.key === key)?.value as T | undefined) ?? fallback;
}

/** What can be sold of a medicine, in words: "2 packs + 5 units". */
export function useStockText() {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  return (m: Pick<PosMedicine, 'sellableQuantity' | 'packSize'>) => {
    const [packs, units] = [Math.floor(m.sellableQuantity / m.packSize), m.sellableQuantity % m.packSize];
    const count = (key: string, value: number) => t(key, { count: value, number: formatNumber(value, format) });
    if (m.sellableQuantity <= 0) return t('outOfStock');
    return [packs > 0 && count('packs', packs), units > 0 && count('units', units)].filter(Boolean).join(' + ');
  };
}
