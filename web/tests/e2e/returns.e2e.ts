import { card, cash, expect, figure, line, medicine, movements, ok, openDrawer, patient, prescriptionById, registerOf, reportOf, saleById, sell, send, stock, test, verifiedPrescription, auditOf, type Counter } from './counter.ts';
import { ownerToken, type Journey } from './pharmacy.ts';

interface SalesReturn {
  id: string;
  returnNumber: string;
  refundTotal: number;
  refunds: { method: string; amount: number }[];
  lines: { id: string; batchNumber: string; quantityBaseUnits: number; disposition: string; dispositionByUserId: string | null }[];
}

const returnById = async (id: string) => ok<SalesReturn>(await ownerToken(), 'GET', `/sales-returns/${id}`);

async function openSale(journey: Journey, invoiceNumber: string): Promise<void> {
  await journey.menu('sales').click();
  await journey.page.getByRole('link', { name: invoiceNumber }).click();
  await expect(journey.page.getByRole('heading', { name: invoiceNumber })).toBeVisible();
}

// CS-05, US-06-21-AC2, US-06-21-AC3, US-06-24-AC2, US-06-24-AC4
test('E2E-09 a sale comes back in two parts and not a third time; a pharmacist inspects what came back', async ({ journey, page, counter, colleague }) => {
  // 147.93 for 20 tablets: 12 of the batch that expires first and 8 of the other.
  const m = await medicine({ packPrice: 73.965, taxRate: 14, batches: [{ number: 'B1', expires: 200, units: 12, cost: 6.25 }, { number: 'B2', expires: 400, units: 50, cost: 6.5 }] });
  const [cashier, pharmacist] = [await journey.user('CASHIER'), await journey.user('PHARMACIST')];
  const drawer = await openDrawer(cashier);
  const sale = await sell(cashier, drawer, 147.93, [line(m, 2)], [cash(150)]);
  await journey.signIn(cashier.email);
  const units = (batch: string) => page.getByLabel(journey.t('returns:quantityOf', { name: m.name, batch }), { exact: true });

  const giveBack = async (quantities: Record<string, string>, refund: string): Promise<SalesReturn> => {
    await openSale(journey, sale.invoiceNumber);
    await journey.link('sales:return').click();
    for (const [batch, quantity] of Object.entries(quantities)) await units(batch).fill(quantity);
    await expect(page.getByRole('status').filter({ hasText: figure(refund) })).toBeVisible();
    await expect(journey.field('returns:refund.cash')).toHaveValue(refund);
    await journey.field('returns:reason').fill('Customer changed mind');
    await journey.button('returns:complete').click();
    await expect(journey.text('returns:messages.completed')).toBeVisible();
    return returnById(page.url().split('/').pop()!);
  };

  const first = await giveBack({ B1: '2', B2: '8' }, '73.97');
  expect(first.returnNumber).toMatch(/^CAI01-RET-\d{4}-\d{6}$/);
  await expect(page.getByRole('heading', { name: first.returnNumber })).toBeVisible();
  expect(first).toMatchObject({ refundTotal: 73.97, refunds: [{ method: 'Cash', amount: 73.97 }] });
  expect(first.lines.map((l) => [l.batchNumber, l.quantityBaseUnits, l.disposition]).sort()).toEqual([['B1', 2, 'PendingInspection'], ['B2', 8, 'PendingInspection']]);
  expect(await auditOf(first.id)).toContain('SALES.RETURN_COMPLETED');
  expect((await saleById(sale.id)).status).toBe('PartiallyReturned');
  expect(await stock(m)).toEqual({ B1: 0, B2: 42 }); // not before the inspection
  expect(await reportOf(drawer)).toMatchObject({ cashSales: 147.93, cashRefunds: 73.97, expectedCash: 573.96 });

  // 10 tablets are left.
  const tooMany = { saleId: sale.id, cashSessionId: drawer, reason: 'Customer changed mind', lines: [{ saleLineId: sale.lines[0].id, quantityBaseUnits: 11 }] };
  const over = await send(cashier.token, 'POST', '/sales-returns', tooMany);
  expect([over.status, over.code]).toEqual([422, 'SALES.RETURN_QUANTITY_EXCEEDED']);
  await openSale(journey, sale.invoiceNumber);
  await journey.link('sales:return').click();
  await units('B1').fill('11');
  await expect(journey.text('returns:tooMany')).toBeVisible();
  await expect(units('B2')).toBeDisabled();
  expect((await reportOf(drawer)).cashRefunds).toBe(73.97);

  const second = await giveBack({ B1: '10' }, '73.96'); // together exactly what was paid
  expect((await saleById(sale.id)).status).toBe('Returned');
  expect(await reportOf(drawer)).toMatchObject({ cashRefunds: 147.93, expectedCash: 500, sales: { returnCount: 2 } });

  await openSale(journey, sale.invoiceNumber);
  await expect(journey.link('sales:return')).toHaveCount(0);
  const third = await send(cashier.token, 'POST', '/sales-returns', { ...tooMany, lines: [{ saleLineId: sale.lines[0].id, quantityBaseUnits: 1 }] });
  expect(third.status).toBeGreaterThanOrEqual(400);
  expect((await reportOf(drawer)).cashRefunds).toBe(147.93);
  await expect(counter.journey.menu('returns')).toBeVisible();

  // Eight tablets go back to their batch, two are spoiled, and the rest goes back as well.
  const other = await colleague();
  await other.journey.signIn(pharmacist.email);
  await other.journey.menu('returns').click();
  await other.journey.link('returns:inspection').click();
  await inspect(other, first.returnNumber, 'B2', m.name, 'Restocked');
  await inspect(other, first.returnNumber, 'B1', m.name, 'Discarded');
  await inspect(other, second.returnNumber, 'B1', m.name, 'Restocked');
  expect(await stock(m)).toEqual({ B1: 10, B2: 50 });
  const back = (await movements(m)).filter((x) => x.type === 'SalesReturn').map((x) => [x.batchNumber, x.quantityDelta, x.unitCost]);
  expect(back.sort()).toEqual([['B1', 10, 6.25], ['B2', 8, 6.5]]);
  const inspected = await returnById(first.id);
  expect(inspected.lines.map((l) => [l.batchNumber, l.disposition]).sort()).toEqual([['B1', 'Discarded'], ['B2', 'Restocked']]);
  for (const l of inspected.lines) expect(l.dispositionByUserId).toBe(pharmacist.id);
  expect([...(await auditOf(first.id)), ...(await Promise.all(first.lines.map((l) => auditOf(l.id)))).flat()]).toContain('SALES.RETURN_DISPOSITION_SET');
  for (const { id } of first.lines) {
    const again = await send(pharmacist.token, 'POST', `/sales-returns/${first.id}/lines/${id}/disposition`, { disposition: 'Restocked' });
    expect([again.status, again.code]).toEqual([409, 'SALES.DISPOSITION_ALREADY_SET']);
  }
});

async function inspect({ journey, page, dialog }: Counter, returnNumber: string, batch: string, name: string, disposition: 'Restocked' | 'Discarded'): Promise<void> {
  const row = page.getByRole('row').filter({ hasText: returnNumber }).filter({ hasText: batch });
  await row.getByRole('button', { name: journey.t(`returns:inspect.${disposition}Of`, { name }) }).click();
  await journey.button(`returns:inspect.${disposition}`, dialog()).click();
  await expect(dialog()).toBeHidden();
  await expect(row).toHaveCount(0);
}

// US-06-20-AC1, US-06-20-AC5, US-06-27-AC4, US-08-15-AC3
test('E2E-10 a manager voids the last sale: stock, money, prescription and register are as before', async ({ journey, counter }) => {
  const [pharmacist, manager] = [await journey.user('PHARMACIST'), await journey.user('MANAGER')];
  const controlled = await medicine({ name: 'Tramal', prescriptionClass: 'Controlled', packSize: 10, packPrice: 60, batches: [{ number: 'T1', expires: 200, units: 12 }, { number: 'T2', expires: 400, units: 50 }] });
  const free = await medicine({ packPrice: 40, batches: [{ number: 'B1', expires: 300, units: 30 }] });
  const person = await patient(pharmacist);
  const prescription = await verifiedPrescription(pharmacist, person.id, controlled, 30);
  const drawer = await openDrawer(pharmacist);
  const sale = await sell(pharmacist, drawer, 160, [line(controlled, 20, 'BaseUnit', { prescriptionItemId: prescription.items[0].id }), line(free, 1)], [card(100), cash(100)]);
  expect(await prescriptionById(prescription.id)).toMatchObject({ status: 'PartiallyDispensed', items: [{ remainingQuantityBaseUnits: 10 }] });
  expect([await stock(controlled), await stock(free)]).toEqual([{ T1: 0, T2: 42 }, { B1: 20 }]);
  expect(await reportOf(drawer)).toMatchObject({ cashSales: 60, expectedCash: 560 });

  await journey.signIn(manager.email);
  await openSale(journey, sale.invoiceNumber);
  await journey.button('sales:void.title').click();
  await expect(counter.dialog()).toContainText(journey.t('sales:void.card')); // the terminal has to give the card amount back
  await journey.field('common:reason', counter.dialog()).fill('Wrong customer cart scanned');
  await journey.button('sales:void.title', counter.dialog()).click();
  await expect(journey.text('sales:void.done')).toBeVisible();
  await expect(journey.button('sales:void.title')).toHaveCount(0);
  await expect(journey.link('sales:return')).toHaveCount(0);

  const voided = await saleById(sale.id);
  expect(voided).toMatchObject({ status: 'Voided', invoiceNumber: sale.invoiceNumber, void: { reason: 'Wrong customer cart scanned' } });
  expect(voided.payments.map((p) => [p.method, p.amount]).sort()).toEqual([['Card', -100], ['Card', 100], ['Cash', -60], ['Cash', 60]]);
  expect([await stock(controlled), await stock(free)]).toEqual([{ T1: 12, T2: 50 }, { B1: 30 }]);
  const back = [...(await movements(controlled)), ...(await movements(free))].filter((x) => x.type === 'SaleVoid').map((x) => [x.batchNumber, x.quantityDelta, x.unitCost, x.sourceDocumentId]);
  expect(back.sort()).toEqual([['B1', 10, 2, sale.id], ['T1', 12, 2, sale.id], ['T2', 8, 2, sale.id]]);
  expect(await reportOf(drawer)).toMatchObject({ cashSales: 60, cashVoids: 60, expectedCash: 500, sales: { saleCount: 0, voidCount: 1 } });
  expect(await auditOf(sale.id)).toContain('SALES.SALE_VOIDED');

  const after = await prescriptionById(prescription.id);
  expect(after).toMatchObject({ status: 'Verified', items: [{ dispensedQuantityBaseUnits: 0, remainingQuantityBaseUnits: 30 }] });
  expect(after.dispensingRecords.map((r) => r.quantityBaseUnits).sort((a, b) => a - b)).toEqual([-12, -8, 8, 12]);
  const reversed = (await registerOf(controlled)).filter((e) => e.entryType === 'Reversal');
  expect(reversed.map((e) => [e.quantityBaseUnits, Boolean(e.reversesEntryId)]).sort()).toEqual([[-12, true], [-8, true]]);
  expect(Math.max(...reversed.map((e) => e.balanceAfterBaseUnits))).toBe(62);

  const again = await send(manager.token, 'POST', `/sales/${sale.id}/void`, { reason: 'Wrong customer cart scanned' });
  expect([again.status, again.code]).toEqual([409, 'SALES.SALE_NOT_VOIDABLE']);
});
