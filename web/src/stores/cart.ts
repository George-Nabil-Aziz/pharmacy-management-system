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

/** The item of a prescription that a line is dispensed for. */
export interface PrescribedItem {
  itemId: string;
  number: string;
  /** Null for a prescription without a patient. */
  patientId: string | null;
  /** Base units that remain to be dispensed. */
  remaining: number;
  /** The pharmacist gives a whole pack although less remains. */
  rounding: boolean;
}

/** Why a medicine is sold in spite of an allergy. */
export interface Acknowledgement {
  medicineId: string;
  allergyId: string;
  reasonCode: string;
  reasonText: string | null;
}

/** A batch that the user picked instead of the first to expire (US-06-15). */
export interface PickedBatch {
  id: string;
  number: string;
  expiryDate: string;
  /** Base units of it that can be sold. */
  available: number;
  reason: string;
}

export interface CartLine {
  key: string;
  medicine: PosMedicine;
  unit: Unit;
  quantity: number;
  discount: Discount | null;
  prescription?: PrescribedItem;
  batch?: PickedBatch;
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
  /** The customer, when they are a known patient. In the browser only the id is stored; the name is empty after a page load. */
  patient: { id: string; name: string; /** Took the place of a file that was merged while the cart was open. */ merged?: boolean } | null;
  acknowledgements: Acknowledgement[];
  /** Somebody who may acknowledge allergies approved exactly the acknowledgements with this hash. */
  allergyApproval: { overrideId: string; contextHash: string; expiresAt: string; by: string } | null;
  pending: PendingSale | null;
  /** The last sale was refused after a card was charged on the terminal. Kept until the next one is sent, whatever happens to the page or the cart. */
  cardCharged: boolean;
}

export const MAX_LINES = 200;
const MAX_QUANTITY = 9_999;

export const newCart = (): Cart => ({ id: crypto.randomUUID(), lines: [], invoiceDiscount: null, discountReason: '', approval: null, patient: null, acknowledgements: [], allergyApproval: null, pending: null, cardCharged: false });

/** Why a change was not made as asked: the most that can be sold of the medicine or remains of the prescription, or no more lines. */
export type CartNotice = { kind: 'limited' | 'outOfStock'; medicine: PosMedicine } | { kind: 'prescribed'; medicine: PosMedicine; remaining: number } | { kind: 'tooManyLines' | 'tooMany' };
type Change = { cart: Cart; notice?: CartNotice };

export const baseUnits = (line: Pick<CartLine, 'unit' | 'quantity' | 'medicine'>) => (line.unit === 'Pack' ? line.quantity * line.medicine.packSize : line.quantity);

/** The highest quantity of a line: what can be sold, without what other lines of the same medicine take. */
function limitOf(cart: Cart, line: CartLine): number {
  const others = cart.lines.filter((l) => l.key !== line.key && l.medicine.id === line.medicine.id).reduce((sum, l) => sum + baseUnits(l), 0);
  const ofBatch = line.batch ? line.batch.available - cart.lines.filter((l) => l.key !== line.key && l.batch?.id === line.batch!.id).reduce((sum, l) => sum + baseUnits(l), 0) : Infinity;
  const left = Math.max(0, Math.min(line.medicine.sellableQuantity - others, ofBatch));
  return Math.min(MAX_QUANTITY, line.unit === 'Pack' ? Math.floor(left / line.medicine.packSize) : left, prescribedLimit(cart, line));
}

/** What remains of the prescription for this line, without what other lines take of it. */
const restOf = (cart: Cart, line: CartLine) =>
  line.prescription ? Math.max(0, line.prescription.remaining - cart.lines.filter((l) => l.key !== line.key && l.prescription?.itemId === line.prescription!.itemId).reduce((sum, l) => sum + baseUnits(l), 0)) : Infinity;

/** The highest quantity that a prescription allows. A pack that cannot be split may go beyond the rest (FR-08-033). */
function prescribedLimit(cart: Cart, line: CartLine): number {
  const rest = restOf(cart, line);
  if (rest === Infinity || line.unit === 'BaseUnit') return rest;
  return line.medicine.allowSplitPack ? Math.floor(rest / line.medicine.packSize) : Math.ceil(rest / line.medicine.packSize);
}

/** Base units of a line above what remains of its prescription. */
export const excessOf = (cart: Cart, line: CartLine) => Math.max(0, baseUnits(line) - restOf(cart, line));

const replace = (cart: Cart, line: CartLine): Cart => ({ ...cart, lines: cart.lines.map((l) => (l.key === line.key ? line : l)) });

/** One more pack. When less than a pack is left of a medicine that is sold by unit, one unit. */
export function addMedicine(cart: Cart, medicine: PosMedicine): Change {
  if (medicine.sellableQuantity <= 0) return { cart, notice: { kind: 'outOfStock', medicine } };
  // What was just read is newer than what the other lines of this medicine remember.
  const fresh = { ...cart, lines: cart.lines.map((l) => (l.medicine.id === medicine.id ? { ...l, medicine } : l)) };
  for (const unit of medicine.allowSplitPack ? (['Pack', 'BaseUnit'] as const) : (['Pack'] as const)) {
    const existing = fresh.lines.find((l) => l.medicine.id === medicine.id && l.unit === unit && !l.prescription && !l.batch);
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
  const byPrescription = limit === prescribedLimit(cart, line);
  const notice: CartNotice | undefined =
    quantity <= limit || limit >= MAX_QUANTITY ? undefined : byPrescription ? { kind: 'prescribed', medicine: line.medicine, remaining: restOf(cart, line) } : { kind: 'limited', medicine: line.medicine };
  return { cart: replace(cart, { ...line, quantity: Math.min(quantity, limit) }), notice };
}

/** Whole packs become units and units become packs when they fill them; otherwise the line starts with 1 pack. */
export function setUnit(cart: Cart, key: string, unit: Unit): Change {
  const line = cart.lines.find((l) => l.key === key)!;
  if (line.unit === unit || (unit === 'BaseUnit' && !line.medicine.allowSplitPack)) return { cart };
  const { packSize } = line.medicine;
  const quantity = unit === 'BaseUnit' ? line.quantity * packSize : line.quantity % packSize === 0 ? line.quantity / packSize : 1;
  if (quantity > MAX_QUANTITY) return { cart, notice: { kind: 'tooMany' } };
  const changed = replace(cart, { ...line, unit });
  if (limitOf(changed, { ...line, unit }) < 1) return { cart, notice: { kind: 'limited', medicine: line.medicine } };
  return setQuantity(changed, key, quantity);
}

export const setDiscount = (cart: Cart, key: string, discount: Discount | null): Cart => ({ ...cart, lines: cart.lines.map((l) => (l.key === key ? { ...l, discount } : l)) });

export const setRounding = (cart: Cart, key: string, rounding: boolean): Cart => ({ ...cart, lines: cart.lines.map((l) => (l.key === key && l.prescription ? { ...l, prescription: { ...l.prescription, rounding } } : l)) });

/** Picks the batch of a line, or none. It must cover the whole line, so the quantity can become smaller. */
export function setBatch(cart: Cart, key: string, batch: PickedBatch | undefined): Change {
  const line = cart.lines.find((l) => l.key === key)!;
  return setQuantity(replace(cart, { ...line, batch }), key, line.quantity);
}

/** What was acknowledged for one patient says nothing about another one. */
export const setPatient = (cart: Cart, patient: Cart['patient']): Cart => ({ ...cart, patient, acknowledgements: [], allergyApproval: null });

/** The file of the patient was merged into another one of the same person while the cart was open. Allergies of both count now, so they are acknowledged again. */
export const setMergedPatient = (cart: Cart, id: string): Cart => ({
  ...setPatient(cart, { id, name: '', merged: true }),
  lines: cart.lines.map((l) => (l.prescription?.patientId && l.prescription.patientId === cart.patient?.id ? { ...l, prescription: { ...l.prescription, patientId: id } } : l)),
});

/** The patient of a prescription in the cart is the patient of the sale (FR-08-034). */
export const patientIsPrescribed = (cart: Cart) => cart.lines.some((l) => l.prescription?.patientId);

/** An item of a prescription with the quantity to start with. */
export interface PrescribedLine {
  medicine: PosMedicine;
  unit: Unit;
  quantity: number;
  prescription: PrescribedItem;
}

/** Puts items of a prescription in the cart. Lines the cart already has for them are replaced, so loading it twice changes nothing. */
export function addPrescribed(cart: Cart, patient: Cart['patient'], items: PrescribedLine[]): Change {
  const loaded = new Set(items.map((i) => i.prescription.itemId));
  const others = cart.lines.filter((l) => !loaded.has(l.prescription?.itemId ?? ''));
  if (others.length + items.length > MAX_LINES) return { cart, notice: { kind: 'tooManyLines' } };
  const next = patient && patient.id !== cart.patient?.id ? setPatient(cart, patient) : cart;
  return { cart: { ...next, lines: [...others, ...items.map((i) => ({ ...i, key: crypto.randomUUID(), discount: null }))] } };
}

export const removeLine = (cart: Cart, key: string): Cart => ({ ...cart, lines: cart.lines.filter((l) => l.key !== key) });

/**
 * What the server found in stock is newer than what the cart remembers. It serves the lines in their order, so the first
 * line that falls short tells what the lines before it left over.
 */
export function learnStock(cart: Cart, shortages: { cartLine: number; medicineId: string; sellable: number }[]): Cart {
  const stock = new Map<string, number>();
  const batches = new Map<string, number>();
  for (const s of shortages) {
    const picked = cart.lines[s.cartLine]?.batch;
    if (picked) {
      // It says how much this batch has, not the medicine.
      if (!batches.has(picked.id)) batches.set(picked.id, cart.lines.slice(0, s.cartLine).filter((l) => l.batch?.id === picked.id).reduce((sum, l) => sum + baseUnits(l), s.sellable));
      continue;
    }
    if (stock.has(s.medicineId)) continue;
    const before = cart.lines.slice(0, s.cartLine).filter((l) => l.medicine.id === s.medicineId);
    stock.set(s.medicineId, before.reduce((sum, l) => sum + baseUnits(l), s.sellable));
  }
  const outdated = (l: CartLine) => (stock.get(l.medicine.id) ?? l.medicine.sellableQuantity) !== l.medicine.sellableQuantity || (l.batch && (batches.get(l.batch.id) ?? l.batch.available) !== l.batch.available);
  const updated = (l: CartLine): CartLine => ({
    ...l,
    medicine: { ...l.medicine, sellableQuantity: stock.get(l.medicine.id) ?? l.medicine.sellableQuantity },
    ...(l.batch && { batch: { ...l.batch, available: batches.get(l.batch.id) ?? l.batch.available } }),
  });
  return cart.lines.some(outdated) ? { ...cart, lines: cart.lines.map((l) => (outdated(l) ? updated(l) : l)) } : cart;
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

/** Without names and medical data (SPEC-06 §17.7): allergies are asked again after a page load. Only a sale without a known result keeps its own body. */
function write(key: string, cart: Cart): boolean {
  try {
    localStorage.setItem(key, JSON.stringify({ ...cart, patient: cart.patient && { id: cart.patient.id, name: '' }, acknowledgements: [], allergyApproval: null }));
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

/** At sign-out. A sale without a known result is kept: only repeating it tells whether it was recorded. So is the reminder to reverse a card, without its cart. */
export function forgetCarts(): void {
  try {
    for (const key of Object.keys(localStorage).filter((k) => k.startsWith(PREFIX))) {
      const { pending, cardCharged } = read(key);
      if (!pending && cardCharged) write(key, { ...newCart(), cardCharged });
      else if (!pending) localStorage.removeItem(key);
    }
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
