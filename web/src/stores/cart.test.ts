import { beforeEach, describe, expect, it, vi } from 'vitest';
import { addMedicine, baseUnits, cartKey, changeCart, forgetCarts, learnStock, MAX_LINES, newCart, openCart, readQuantity, setBatch, setDiscount, setQuantity, setUnit, useCart, type Cart, type PosMedicine } from './cart';

const medicine = (id: string, values: Partial<PosMedicine> = {}): PosMedicine => ({
  id, code: id, tradeNameEn: id, tradeNameAr: null, strengthText: null, dosageFormNameEn: 'Tablet', dosageFormNameAr: null, packSize: 10, allowSplitPack: false, baseUnitNameEn: 'tablet', baseUnitNameAr: null,
  packPrice: 10, baseUnitPrice: null, taxRatePercent: 0, requiresPrescription: false, isControlled: false, sellableQuantity: 1000, nearestExpiry: null, ...values,
});
const A = medicine('A');
const B = medicine('B', { packSize: 20, allowSplitPack: true, baseUnitPrice: 6 });
const cartOf = (...medicines: PosMedicine[]) => medicines.reduce((cart, m) => addMedicine(cart, m).cart, newCart());
const only = (cart: Cart) => cart.lines[0];

describe('lines of the cart', () => {
  // US-06-03-AC1, TS-06-013
  it('counts packs and base units, and base units only of a medicine that may be split', () => {
    let cart = cartOf(B, A);
    cart = setQuantity(setUnit(cart, cart.lines[0].key, 'BaseUnit').cart, cart.lines[0].key, 7).cart;
    cart = setQuantity(cart, cart.lines[1].key, 2).cart;
    expect(cart.lines.map((l) => [l.unit, l.quantity, baseUnits(l)])).toEqual([['BaseUnit', 7, 7], ['Pack', 2, 20]]);
    expect(setUnit(cart, cart.lines[1].key, 'BaseUnit').cart.lines[1].unit).toBe('Pack');
  });

  it('turns packs into units and back only when they fill packs', () => {
    const cart = cartOf(B, B);
    const { key } = only(cart);
    const units = setUnit(cart, key, 'BaseUnit').cart;
    expect(only(units).quantity).toBe(40);
    expect(only(setUnit(units, key, 'Pack').cart).quantity).toBe(2);
    expect(only(setUnit(setQuantity(units, key, 7).cart, key, 'Pack').cart).quantity).toBe(1);
  });

  // FR-06-008, US-06-03-AC2
  it('keeps packs that are more than 9,999 units', () => {
    const cart = cartOf(medicine('Z', { allowSplitPack: true, sellableQuantity: 50_000 }));
    const { cart: full } = setQuantity(cart, only(cart).key, 1000);
    const { cart: after, notice } = setUnit(full, only(full).key, 'BaseUnit');
    expect([only(after).unit, only(after).quantity, notice?.kind]).toEqual(['Pack', 1000, 'tooMany']);
  });

  // US-06-03-AC2, TS-06-014
  it('reads only whole quantities from 1 to 9,999', () => {
    for (const wrong of ['0', '-1', '2.5', '10000', '', 'abc', '1e3']) expect(readQuantity(wrong), wrong).toBeNull();
    expect([readQuantity('1'), readQuantity('9999'), readQuantity('١٢')]).toEqual([1, 9999, 12]);
  });

  // US-06-03-AC3, TS-06-015
  it('keeps a line within what can be sold and leaves the others alone', () => {
    const cart = cartOf(medicine('C', { sellableQuantity: 25 }), A);
    const { cart: capped, notice } = setQuantity(cart, only(cart).key, 3);
    expect(capped.lines.map((l) => l.quantity)).toEqual([2, 1]);
    expect(notice).toMatchObject({ kind: 'limited', medicine: { sellableQuantity: 25 } });
    expect(setQuantity(cart, only(cart).key, 2).notice).toBeUndefined();
  });

  it('counts packs and units of one medicine together', () => {
    const scarce = medicine('D', { packSize: 20, allowSplitPack: true, sellableQuantity: 45 });
    const cart = cartOf(scarce, scarce, scarce); // the third pack does not exist: one unit
    expect(cart.lines.map((l) => [l.unit, l.quantity])).toEqual([['Pack', 2], ['BaseUnit', 1]]);
    expect(setQuantity(cart, cart.lines[1].key, 9).cart.lines[1].quantity).toBe(5);
  });

  // US-06-01-AC3
  it('does not add what is out of stock', () => {
    const { cart, notice } = addMedicine(newCart(), medicine('E', { sellableQuantity: 0 }));
    expect([cart.lines.length, notice?.kind]).toEqual([0, 'outOfStock']);
  });

  it('has at most 200 lines', () => {
    const full = cartOf(...Array.from({ length: MAX_LINES }, (_, i) => medicine(`m${i}`)));
    const { cart, notice } = addMedicine(full, A);
    expect([cart.lines.length, notice?.kind]).toEqual([200, 'tooManyLines']);
    expect(addMedicine(full, medicine('m0')).cart.lines[0].quantity).toBe(2);
  });

  it('believes the newest stock', () => {
    const cart = learnStock(cartOf(A), [{ cartLine: 0, medicineId: 'A', sellable: 5 }]);
    expect(only(cart).medicine.sellableQuantity).toBe(5);
    expect(learnStock(cart, [{ cartLine: 0, medicineId: 'A', sellable: 5 }])).toBe(cart);
    // 2 packs and 1 unit of 20: the packs were served and 3 units are left for the second line.
    const scarce = medicine('D', { packSize: 20, allowSplitPack: true, sellableQuantity: 45 });
    const both = learnStock(cartOf(scarce, scarce, scarce), [{ cartLine: 1, medicineId: 'D', sellable: 3 }]);
    expect(both.lines.map((l) => l.medicine.sellableQuantity)).toEqual([43, 43]);
    expect(setQuantity(both, both.lines[1].key, 9).cart.lines[1].quantity).toBe(3);
  });
});

describe('a picked batch', () => {
  const batch = { id: 'b2', number: 'B2', expiryDate: '2027-04-30', available: 25, reason: 'Customer box' };
  const D = medicine('D', { allowSplitPack: true, sellableQuantity: 100 });

  // US-06-15-AC3
  it('must cover the whole line and is shared by its lines', () => {
    const start = cartOf(D);
    const cart = setQuantity(start, only(start).key, 5).cart;
    const picked = setBatch(cart, only(cart).key, batch);
    expect([only(picked.cart).quantity, picked.notice?.kind]).toEqual([2, 'limited']);
    // Scanned again: a line of its own, which the system takes from the first batch.
    const both = addMedicine(picked.cart, D).cart;
    expect(both.lines.map((l) => [l.quantity, l.batch?.id])).toEqual([[2, 'b2'], [1, undefined]]);
    expect(only(setBatch(both, both.lines[0].key, undefined).cart).batch).toBeUndefined();
  });

  it('learns the stock of the batch, not of the medicine', () => {
    const start = cartOf(D);
    const learned = learnStock(setBatch(start, only(start).key, batch).cart, [{ cartLine: 0, medicineId: 'D', sellable: 4 }]);
    expect([only(learned).batch!.available, only(learned).medicine.sellableQuantity]).toEqual([4, 100]);
    expect(learnStock(learned, [{ cartLine: 0, medicineId: 'D', sellable: 4 }])).toBe(learned);
  });
});

describe('the cart in the browser', () => {
  const key = cartKey('u1', 'b1');
  const lines = () => useCart.getState().cart.lines;
  const reload = () => {
    useCart.setState({ key: '', cart: newCart() });
    openCart(key);
  };
  beforeEach(() => {
    localStorage.clear();
    forgetCarts();
    openCart(key);
  });

  // US-06-03-AC4, TS-06-016
  it('survives a page load with quantities, units and discounts, per user and branch, and ends at sign-out', () => {
    changeCart(key, () => {
      const cart = cartOf(A, B, medicine('C'));
      return setDiscount(setQuantity(setUnit(cart, cart.lines[1].key, 'BaseUnit').cart, cart.lines[1].key, 7).cart, cart.lines[0].key, { type: 'Percent', value: '5' });
    });
    const before = useCart.getState().cart;
    reload();
    expect(useCart.getState().cart).toEqual(before);
    openCart(cartKey('u1', 'b2'));
    expect(lines()).toHaveLength(0);
    openCart(key);
    expect(lines()).toHaveLength(3);
    forgetCarts();
    openCart(key);
    expect(lines()).toHaveLength(0);
  });

  // SPEC-06 §17.7, SECURITY-ARCHITECTURE §10.2
  it('writes neither the name nor the allergies of a patient into the browser', () => {
    changeCart(key, () => ({
      ...cartOf(A), patient: { id: 'p1', name: 'Mona Adel' }, acknowledgements: [{ medicineId: 'A', allergyId: 'secret-allergy', reasonCode: 'Other', reasonText: 'Took it before' }],
      allergyApproval: { overrideId: 'o1', contextHash: 'h', expiresAt: '2030-01-01T00:00:00Z', by: 'Boss' },
    }));
    expect(useCart.getState().cart.patient?.name).toBe('Mona Adel');
    for (const secret of ['Mona', 'secret-allergy', 'Took it before', 'o1']) expect(localStorage.getItem(key)).not.toContain(secret);
    reload();
    expect(useCart.getState().cart).toMatchObject({ patient: { id: 'p1' }, acknowledgements: [], allergyApproval: null });
  });

  it('keeps a sale with an unknown result also after a sign-out', () => {
    changeCart(key, () => ({ ...cartOf(A), pending: { key: 'k', body: {}, total: 10, sentAt: '2026-12-24T10:00:00Z' } }));
    forgetCarts();
    openCart(key);
    expect(useCart.getState().cart.pending?.key).toBe('k');
  });

  // US-06-13-AC5, CS-09
  it('keeps only the reminder to reverse a card after a sign-out', () => {
    changeCart(key, () => ({ ...cartOf(A), patient: { id: 'p1', name: 'Mona Adel' }, cardCharged: true }));
    forgetCarts();
    openCart(key);
    expect(useCart.getState().cart).toMatchObject({ lines: [], patient: null, cardCharged: true });
  });

  it('follows another window of the same user', () => {
    changeCart(key, () => cartOf(A));
    localStorage.setItem(key, JSON.stringify(newCart()));
    window.dispatchEvent(new StorageEvent('storage', { key }));
    expect(lines()).toHaveLength(0);
  });

  it('works without storage and says so', () => {
    const blocked = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    changeCart(key, () => cartOf(A));
    expect([lines().length, useCart.getState().stored]).toEqual([1, false]);
    blocked.mockRestore();
  });

  it('starts empty when the stored cart cannot be read', () => {
    localStorage.setItem(key, '{broken');
    reload();
    expect(lines()).toHaveLength(0);
  });
});
