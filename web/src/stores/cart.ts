import { create } from 'zustand';
import { toWesternDigits } from '../lib/format';

/** A medicine as the POS search returns it, with the prices and the stock of the branch at that moment. */
export interface PosMedicine {
  id: string;
  code: string;
  tradeNameEn: string;
  tradeNameAr: string | null;
  strengthText: string | null;
  dosageFormNameEn: string;
  dosageFormNameAr: string | null;
  packSize: number;
  allowSplitPack: boolean;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  packPrice: number;
  baseUnitPrice: number | null;
  taxRatePercent: number;
  requiresPrescription: boolean;
  isControlled: boolean;
  /** In base units. Only the sale itself decides. */
  sellableQuantity: number;
  nearestExpiry: string | null;
}

export type Unit = 'Pack' | 'BaseUnit';

/** The value stays text, so it never becomes a floating point number. */
export interface Discount {
  type: 'Percent' | 'Amount';
  value: string;
}

export interface CartLine {
  key: string;
  medicine: PosMedicine;
  unit: Unit;
  quantity: number;
  discount: Discount | null;
}

/** A discount a manager approved for this cart, up to `percent`. */
export interface Approval {
  overrideId: string;
  percent: number;
  expiresAt: string;
  by: string;
}

/** A sale that was sent and whose result is not known yet. It may only be sent again exactly like this. */
export interface PendingSale {
  key: string;
  body: unknown;
  total: number;
  sentAt: string;
}

export interface Cart {
  /** A new one for every sale, so the requests of two sales are never equal. */
  id: string;
  lines: CartLine[];
  invoiceDiscount: Discount | null;
  discountReason: string;
  approval: Approval | null;
  pending: PendingSale | null;
}

export const MAX_LINES = 200;
const MAX_QUANTITY = 9_999;

export const newCart = (): Cart => ({ id: crypto.randomUUID(), lines: [], invoiceDiscount: null, discountReason: '', approval: null, pending: null });

/** Why a change was not made as asked: the most that can be sold of the medicine, or no more lines. */
export type CartNotice = { kind: 'limited' | 'outOfStock'; medicine: PosMedicine } | { kind: 'tooManyLines' };
type Change = { cart: Cart; notice?: CartNotice };

export const baseUnits = (line: Pick<CartLine, 'unit' | 'quantity' | 'medicine'>) => (line.unit === 'Pack' ? line.quantity * line.medicine.packSize : line.quantity);

/** The highest quantity of a line: what can be sold, without what other lines of the same medicine take. */
function limitOf(cart: Cart, line: CartLine): number {
  const others = cart.lines.filter((l) => l.key !== line.key && l.medicine.id === line.medicine.id).reduce((sum, l) => sum + baseUnits(l), 0);
  const left = Math.max(0, line.medicine.sellableQuantity - others);
  return Math.min(MAX_QUANTITY, line.unit === 'Pack' ? Math.floor(left / line.medicine.packSize) : left);
}

const replace = (cart: Cart, line: CartLine): Cart => ({ ...cart, lines: cart.lines.map((l) => (l.key === line.key ? line : l)) });

/** One more pack. When less than a pack is left of a medicine that is sold by unit, one unit. */
export function addMedicine(cart: Cart, medicine: PosMedicine): Change {
  if (medicine.sellableQuantity <= 0) return { cart, notice: { kind: 'outOfStock', medicine } };
  // What was just read is newer than what the other lines of this medicine remember.
  const fresh = { ...cart, lines: cart.lines.map((l) => (l.medicine.id === medicine.id ? { ...l, medicine } : l)) };
  for (const unit of medicine.allowSplitPack ? (['Pack', 'BaseUnit'] as const) : (['Pack'] as const)) {
    const existing = fresh.lines.find((l) => l.medicine.id === medicine.id && l.unit === unit);
    const line = existing ? { ...existing, quantity: existing.quantity + 1 } : { key: crypto.randomUUID(), medicine, unit, quantity: 1, discount: null };
    if (line.quantity > limitOf(fresh, line)) continue;
    if (existing) return { cart: replace(fresh, line) };
    if (fresh.lines.length >= MAX_LINES) return { cart: fresh, notice: { kind: 'tooManyLines' } };
    return { cart: { ...fresh, lines: [...fresh.lines, line] } };
  }
  return { cart: fresh, notice: { kind: 'limited', medicine } };
}

/** The quantity somebody typed, or null when it is not a whole number from 1 to 9,999. */
export function readQuantity(text: string): number | null {
  const digits = toWesternDigits(text).trim();
  return /^\d{1,4}$/.test(digits) && Number(digits) >= 1 ? Number(digits) : null;
}

export function setQuantity(cart: Cart, key: string, quantity: number): Change {
  const line = cart.lines.find((l) => l.key === key)!;
  const limit = Math.max(1, limitOf(cart, line));
  const notice = quantity > limit && limit < MAX_QUANTITY ? ({ kind: 'limited', medicine: line.medicine } as const) : undefined;
  return { cart: replace(cart, { ...line, quantity: Math.min(quantity, limit) }), notice };
}

/** Whole packs become units and units become packs when they fill them; otherwise the line starts with 1 pack. */
export function setUnit(cart: Cart, key: string, unit: Unit): Change {
  const line = cart.lines.find((l) => l.key === key)!;
  if (line.unit === unit || (unit === 'BaseUnit' && !line.medicine.allowSplitPack)) return { cart };
  const { packSize } = line.medicine;
  const quantity = unit === 'BaseUnit' ? line.quantity * packSize : line.quantity % packSize === 0 ? line.quantity / packSize : 1;
  const changed = replace(cart, { ...line, unit });
  if (limitOf(changed, { ...line, unit }) < 1) return { cart, notice: { kind: 'limited', medicine: line.medicine } };
  return setQuantity(changed, key, quantity);
}

export const setDiscount = (cart: Cart, key: string, discount: Discount | null): Cart => ({ ...cart, lines: cart.lines.map((l) => (l.key === key ? { ...l, discount } : l)) });

export const removeLine = (cart: Cart, key: string): Cart => ({ ...cart, lines: cart.lines.filter((l) => l.key !== key) });

/**
 * What the server found in stock is newer than what the cart remembers. It serves the lines in their order, so the first
 * line that falls short tells what the lines before it left over.
 */
export function learnStock(cart: Cart, shortages: { cartLine: number; medicineId: string; sellable: number }[]): Cart {
  const stock = new Map<string, number>();
  for (const s of shortages) {
    if (stock.has(s.medicineId)) continue;
    const before = cart.lines.slice(0, s.cartLine).filter((l) => l.medicine.id === s.medicineId);
    stock.set(s.medicineId, before.reduce((sum, l) => sum + baseUnits(l), s.sellable));
  }
  const outdated = (l: CartLine) => stock.has(l.medicine.id) && stock.get(l.medicine.id) !== l.medicine.sellableQuantity;
  return cart.lines.some(outdated) ? { ...cart, lines: cart.lines.map((l) => (outdated(l) ? { ...l, medicine: { ...l.medicine, sellableQuantity: stock.get(l.medicine.id)! } } : l)) } : cart;
}

/** ------ The cart of one user in one branch, kept in the browser until it is sold (FR-06-007) ------ */

const PREFIX = 'pms-cart:';
export const cartKey = (userId: string, branchId: string) => `${PREFIX}${userId}:${branchId}`;

interface CartState {
  key: string;
  cart: Cart;
  /** False when the browser does not store anything: the cart is lost when the page is loaded again. */
  stored: boolean;
}

export const useCart = create<CartState>(() => ({ key: '', cart: newCart(), stored: true }));

function read(key: string): Cart {
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? 'null') as Cart | null;
    return saved && Array.isArray(saved.lines) ? { ...newCart(), ...saved } : newCart();
  } catch {
    return newCart();
  }
}

function write(key: string, cart: Cart): boolean {
  try {
    localStorage.setItem(key, JSON.stringify(cart));
    return true;
  } catch {
    return false;
  }
}

export function openCart(key: string): void {
  if (useCart.getState().key === key) return;
  const cart = read(key);
  useCart.setState({ key, cart, stored: write(key, cart) });
}

/** Changes a cart, also one that is no longer on the screen: the answer to a sale can arrive after the user left the page. */
export function changeCart(key: string, change: (cart: Cart) => Cart): void {
  const state = useCart.getState();
  const cart = change(state.key === key ? state.cart : read(key));
  const stored = write(key, cart);
  if (state.key === key) useCart.setState({ cart, stored });
}

/** At sign-out. A sale without a known result is kept: only repeating it tells whether it was recorded. */
export function forgetCarts(): void {
  try {
    for (const key of Object.keys(localStorage).filter((k) => k.startsWith(PREFIX))) if (!read(key).pending) localStorage.removeItem(key);
  } catch {
    // nothing was stored
  }
  useCart.setState({ key: '', cart: newCart() });
}

// Another window of the same user has the same cart, so a sale completed there cannot be sent from here again.
window.addEventListener('storage', (e) => {
  const { key } = useCart.getState();
  if (key && (e.key === key || e.key === null)) useCart.setState({ cart: read(key) });
});
