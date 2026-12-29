import { cash, card, expect, figure, line, medicine, movements, openDrawer, drawerOf, auditEntries, auditOf, ok, reportOf, saleById, salesOf, sell, send, stock, test, traces, trySale } from './counter.ts';
import { PASSWORD } from './environment.ts';
import { Journey } from './pharmacy.ts';

for (const theme of ['light', 'dark'] as const) {
  // US-06-08-AC1, US-06-02-AC1, US-06-03-AC1, US-06-13-AC2, US-06-16-AC1, US-06-17-AC1, US-04-04-AC2, FR-06-021
  test(`E2E-05 a cashier opens the drawer, scans, sells packs and tablets with a discount for card and cash, and prints (${theme})`, async ({ journey, page, counter }) => {
    // 90.00 with 14% tax for 20 tablets, 4.50 for one; the expired batch comes first by date.
    const tablets = await medicine({
      name: 'Augmentin', packSize: 20, packPrice: 90, taxRate: 14,
      batches: [{ number: 'OLD', expires: -5, units: 60 }, { number: 'LATE', expires: 700, units: 100, cost: 2.5 }, { number: 'EARLY', expires: 200, units: 30, cost: 2.25 }],
    });
    const syrup = await medicine({ name: 'Syrup', packSize: 10, packPrice: 55.5, split: false, batches: [{ number: 'S1', expires: 400, units: 100 }] });
    const cashier = await journey.user('CASHIER');
    await ok(cashier.token, 'PUT', '!/me/preferences', { language: journey.language, theme: theme === 'dark' ? 'Dark' : 'Light' });

    await journey.signIn(cashier.email);
    if (theme === 'dark') await expect(page.locator('html')).toHaveClass(/dark/);
    else await expect(page.locator('html')).not.toHaveClass(/dark/);
    await journey.menu('pos').click();
    await expect(counter.search()).toHaveCount(0); // nothing is sold without a drawer
    await expect(counter.payButton()).toHaveCount(0);
    await journey.field('cash:openingFloatInput').fill('500');
    await journey.button('cash:open').click();
    await expect(counter.search()).toBeFocused();
    const drawer = await drawerOf(cashier);
    expect(await reportOf(drawer)).toMatchObject({ type: 'X', openingFloat: 500, expectedCash: 500, session: { status: 'Open' } });
    expect(await auditOf(drawer)).toContain('SALES.CASH_SESSION_OPENED');

    // The same barcode twice is one line with two packs.
    await counter.scan(syrup);
    const syrupLine = counter.lines(syrup);
    await expect(counter.quantity(syrupLine, syrup)).toHaveValue('1');
    await counter.scan(syrup);
    await expect(counter.quantity(syrupLine, syrup)).toHaveValue('2');
    await expect(syrupLine).toHaveCount(1);
    await expect(counter.unit(syrupLine, syrup)).toHaveCount(0); // not sold by the tablet
    await expect(syrupLine.getByRole('paragraph').filter({ hasText: new RegExp(`^${journey.t('pos:pack')}$`) })).toBeVisible();

    // Seven tablets, and two packs of the same medicine on a line of their own.
    await counter.scan(tablets);
    await counter.unit(counter.lines(tablets), tablets).selectOption('BaseUnit');
    await counter.quantity(counter.lines(tablets), tablets).fill('7');
    await counter.scan(tablets);
    await expect(counter.lines(tablets)).toHaveCount(2);
    await counter.scan(tablets);
    await expect(counter.quantity(counter.lines(tablets).nth(1), tablets)).toHaveValue('2');
    await expect(counter.quantity(counter.lines(tablets).nth(0), tablets)).toHaveValue('7');

    // 5% is what a cashier may give: 5.55 of 111.00.
    await syrupLine.getByRole('button', { name: journey.t('pos:discountOf', { name: syrup.name }) }).click();
    await journey.field('pos:discountValue', counter.dialog()).fill('5');
    await journey.field('pos:discountReason', counter.dialog()).fill('Regular customer');
    await journey.button('pos:applyDiscount', counter.dialog()).click();
    await expect(counter.dialog()).toBeHidden();
    // 31.50 + 180.00 + 105.45; the tax in 211.50 is 3.87 + 22.11.
    for (const amount of ['322.50', '5.55', '290.97', '25.98', '316.95']) await expect(counter.totals()).toContainText(figure(amount));

    await expect(counter.payButton()).toBeEnabled();
    await page.keyboard.press('F9');
    await journey.button('pos:payment.addCard', counter.dialog()).click();
    await journey.field('pos:payment.amount', counter.dialog()).fill('100');
    await journey.field('pos:payment.reference', counter.dialog()).fill('A1B2C3D4');
    await journey.field('pos:payment.last4', counter.dialog()).fill('4242');
    await journey.field('pos:payment.cash', counter.dialog()).fill('220');
    await expect(counter.dialog().getByRole('status')).toContainText(figure('3.05'));
    const sale = await counter.completeSale();
    await expect(counter.completed()).toContainText(figure('3.05'));
    await expect(journey.text('pos:emptyCart')).toBeVisible();

    // The receipt has the language of the branch, whatever language the cashier reads.
    const receipt = await counter.printed();
    const arabic = new Journey(page, 'ar');
    expect(receipt.width).toBeCloseTo(72, 0);
    expect(receipt.direction).toBe('rtl');
    expect(receipt.row(arabic.t('invoice:number'))).toBe(sale.invoiceNumber);
    expect(receipt.row(arabic.t('invoice:cashier'))).toBe(cashier.fullName);
    for (const text of ['صيدلية النور', 'الفرع الرئيسي', tablets.name, syrup.name]) expect(receipt.text).toContain(text);
    for (const [label, amount] of [['gross', '322.50'], ['discounts', '5.55'], ['net', '290.97'], ['total', '316.95'], ['tendered', '220.00'], ['change', '3.05']]) {
      expect(receipt.row(arabic.t(`invoice:${label}`)), label).toMatch(figure(amount));
    }
    expect(receipt.row(arabic.t('invoice:taxAt', { rate: 14 }))).toMatch(figure('25.98'));
    expect(receipt.row(arabic.t('invoice:methods.Card'))).toMatch(figure('100.00'));
    expect(receipt.row(arabic.t('invoice:methods.Cash'))).toMatch(figure('216.95'));
    expect(receipt.text).not.toContain(arabic.t('invoice:copy'));

    // What the server recorded.
    expect(sale).toMatchObject({ status: 'Completed', totalAmount: 316.95, netAmount: 290.97, taxAmount: 25.98, prints: [{ copyNumber: 0, format: 'Thermal80mm', language: 'ar' }] });
    expect(sale.payments).toHaveLength(2);
    expect(sale.payments).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ method: 'Card', amount: 100, terminalReference: 'A1B2C3D4', cardLast4: '4242' }),
        expect.objectContaining({ method: 'Cash', amount: 216.95, tenderedAmount: 220, changeAmount: 3.05 }),
      ]),
    );
    expect(await reportOf(drawer)).toMatchObject({ cashSales: 216.95, expectedCash: 716.95 });
    // First what expires first, never what has expired: 47 tablets are all 30 of the early batch and 17 of the late one.
    expect(await stock(tablets)).toEqual({ OLD: 60, EARLY: 0, LATE: 83 });
    expect(await stock(syrup)).toEqual({ S1: 80 });
    const taken = sale.lines.filter((l) => l.medicineId === tablets.id).flatMap((l) => l.batches.map((b) => [b.batchNumber, b.quantityBaseUnits, b.unitCost]));
    expect(taken).toEqual([['EARLY', 7, 2.25], ['EARLY', 23, 2.25], ['LATE', 17, 2.5]]);
    expect((await movements(tablets)).map((m) => [m.type, m.batchNumber, m.quantityDelta]).sort()).toEqual([['Sale', 'EARLY', -23], ['Sale', 'EARLY', -7], ['Sale', 'LATE', -17]]);

    // Every later print is a numbered copy.
    await counter.completed().getByRole('link').click();
    await expect(page.getByRole('heading', { name: sale.invoiceNumber })).toBeVisible();
    for (const copy of [1, 2]) {
      await journey.button('sales:reprint').click();
      expect((await counter.printed(copy + 1)).text).toContain(arabic.t('invoice:copyNumber', { number: copy }));
    }
    expect((await saleById(sale.id)).prints.map((p) => p.copyNumber)).toEqual([0, 1, 2]);
  });
}

// US-06-06-AC4, US-06-07-AC1, US-06-07-AC2, US-01-17-AC1
test('E2E-06 a discount above the limit of the cashier needs the approval of a manager', async ({ journey, page, counter }) => {
  const m = await medicine({ packPrice: 200, batches: [{ number: 'B1', expires: 300, units: 50 }] });
  const [cashier, manager] = [await journey.user('CASHIER'), await journey.user('MANAGER')];
  const drawer = await openDrawer(cashier);
  await journey.signIn(cashier.email);
  await counter.open();
  await counter.add(m);
  await counter.lines(m).getByRole('button', { name: journey.t('pos:discountOf', { name: m.name }) }).click();
  await journey.field('pos:discountValue', counter.dialog()).fill('10');
  await journey.button('pos:applyDiscount', counter.dialog()).click();
  await expect(journey.text('pos:approval.needed', { percent: 10, limit: 5 })).toBeVisible();
  await expect(counter.payButton()).toBeDisabled();

  const before = await traces(drawer, m);
  const refused = await trySale(cashier, drawer, 180, [line(m, 1, 'Pack', { discount: { type: 'Percent', value: 10 } })], undefined, { discountReason: 'Loyal customer' });
  expect([refused.status, refused.code]).toEqual([422, 'SALES.DISCOUNT_LIMIT_EXCEEDED']);
  expect(await traces(drawer, m)).toEqual(before);

  await journey.button('pos:approval.request').click();
  await journey.field('pos:discountReason', counter.dialog()).fill('Loyal customer');
  await counter.approve(manager, 'Not-the-password-1');
  await expect(journey.text('errors:IDENTITY.OVERRIDE_DENIED')).toBeVisible();
  const asked = page.waitForResponse('**/auth/override');
  await counter.approve(manager, PASSWORD);
  const answer = await asked;
  const granted = (await answer.json()) as { managerOverrideId: string; expiresAt: string };
  expect(answer.status()).toBe(200);
  expect(Math.abs(Date.parse(granted.expiresAt) - Date.now() - 120_000)).toBeLessThan(20_000);
  expect(await auditOf(granted.managerOverrideId)).toContain('IDENTITY.OVERRIDE_GRANTED');
  await expect(counter.dialog()).toBeHidden();
  await expect(journey.text('pos:approval.given', { name: manager.fullName, percent: 10 })).toBeVisible();
  const kept = await page.evaluate<string>('JSON.stringify([{ ...localStorage }, { ...sessionStorage }])');
  for (const secret of [manager.email, PASSWORD]) expect(kept).not.toContain(secret);
  await expect(page.getByRole('link', { name: journey.t('navigation:accountOf', { name: cashier.fullName }) })).toBeVisible(); // still signed in

  await counter.takeCash('200');
  const sale = await counter.completeSale();
  expect(sale).toMatchObject({ totalAmount: 180, discountPercent: 10, discountReason: 'Loyal customer' });
  expect(await stock(m)).toEqual({ B1: 40 });
  expect((await reportOf(drawer)).cashSales).toBe(180);
  const approval = (await auditEntries(sale.id)).find((e) => e.eventCode === 'SALES.DISCOUNT_OVERRIDE_APPROVED')!;
  expect(approval.actorUserId).toBe(cashier.id);
  expect(JSON.stringify(await ok(manager.token, 'GET', `!/audit/logs/${approval.id}`))).toContain(manager.id);
});

// CS-02, US-06-03-AC3; of US-06-12 the refusal of a medicine whose only stock has expired
test('E2E-07 expired stock is neither offered nor sold', async ({ journey, page, counter }) => {
  const gone = await medicine({ name: 'Expired', batches: [{ number: 'OLD', expires: -1, units: 100 }] });
  const some = await medicine({ name: 'Partly', packSize: 10, batches: [{ number: 'OLD', expires: -30, units: 100 }, { number: 'NEW', expires: 300, units: 25 }] });
  const other = await medicine({ name: 'Other', batches: [{ number: 'B1', expires: 300, units: 100 }] });
  const cashier = await journey.user('CASHIER');
  const drawer = await openDrawer(cashier);
  await journey.signIn(cashier.email);
  await counter.open();

  const choice = await counter.find(counter.search(), gone.name);
  await expect(choice).toHaveAttribute('aria-disabled', 'true');
  await expect(choice).toContainText(journey.t('pos:outOfStock'));
  await choice.click({ force: true }); // Playwright would wait until it can be chosen
  const refusal = page.getByRole('alert').filter({ hasText: gone.name });
  await expect(refusal).toContainText(journey.t('pos:noneAvailable'));
  await counter.search().fill('');
  await counter.scan(gone);
  await expect(refusal).toContainText(journey.t('pos:noneAvailable'));
  await expect(journey.text('pos:emptyCart')).toBeVisible();
  await expect(counter.payButton()).toBeDisabled();

  const before = await traces(drawer, gone);
  const refused = await trySale(cashier, drawer, 50, [line(gone, 1)]);
  expect([refused.status, refused.code, refused.body.shortages?.map((s) => s.sellable)]).toEqual([409, 'INVENTORY.INSUFFICIENT_STOCK', [0]]);
  expect(await traces(drawer, gone)).toEqual(before);

  // Of 125 tablets only the 25 that have not expired count.
  await counter.add(other);
  await counter.add(some);
  await counter.quantity(counter.lines(some), some).fill('3');
  const available = `${journey.t(journey.language === 'ar' ? 'pos:packs_two' : 'pos:packs_other', { number: 2 })} + ${journey.t(journey.language === 'ar' ? 'pos:units_few' : 'pos:units_other', { number: 5 })}`;
  await expect(page.getByRole('status').filter({ hasText: some.name })).toContainText(journey.t('pos:onlyAvailable', { stock: available }));
  await expect(counter.quantity(counter.lines(some), some)).toHaveValue('2');
  await expect(counter.quantity(counter.lines(other), other)).toHaveValue('1');
  await counter.takeCash('150');
  await counter.completeSale();
  expect(await stock(some)).toEqual({ OLD: 100, NEW: 5 });
});

// CS-09, US-06-13-AC3, US-06-13-AC5
test('E2E-08 without a confirmed payment nothing is sold', async ({ journey, page, counter }) => {
  const m = await medicine({ packPrice: 80, batches: [{ number: 'B1', expires: 300, units: 10 }] });
  const [cashier, other] = [await journey.user('CASHIER'), await journey.user('CASHIER')];
  const [drawer, otherDrawer] = [await openDrawer(cashier), await openDrawer(other)];
  const before = await traces(drawer, m);
  await journey.signIn(cashier.email);
  await counter.open();
  await counter.add(m);

  // The terminal declined the card, so there is no reference.
  await counter.takeCash('');
  await expect(counter.completeButton()).toBeDisabled();
  await journey.button('pos:payment.addCard', counter.dialog()).click();
  await expect(journey.field('pos:payment.amount', counter.dialog())).toHaveValue('80.00');
  await expect(counter.completeButton()).toBeDisabled();
  await page.keyboard.press('Enter');
  await expect(counter.dialog()).toBeVisible();
  await journey.button('pos:payment.removeCard', counter.dialog()).click();
  await journey.field('pos:payment.cash', counter.dialog()).fill('79.99');
  await expect(counter.completeButton()).toBeDisabled();
  await journey.button('pos:payment.back', counter.dialog()).click();
  await expect(counter.dialog()).toBeHidden();
  await expect(counter.quantity(counter.lines(m), m)).toHaveValue('1'); // the cart is still there
  const refused = await trySale(cashier, drawer, 80, [line(m, 1)], [card(50), cash(20)]);
  expect([refused.status, refused.code]).toEqual([422, 'SALES.PAYMENT_INSUFFICIENT']);
  expect(await traces(drawer, m)).toEqual(before);

  // The terminal charged the card, but somebody else was faster: the cashier has to give the money back.
  await counter.takeCash('');
  await journey.button('pos:payment.addCard', counter.dialog()).click();
  await journey.field('pos:payment.reference', counter.dialog()).fill('TERM0001');
  await expect(counter.completeButton()).toBeEnabled();
  const faster = await trySale(other, otherDrawer, 80, [line(m, 1)]);
  expect(faster.status).toBe(201);
  await counter.completeButton().click();
  await expect(journey.text('pos:cardCharged')).toBeVisible();
  await expect(counter.completed()).toHaveCount(0);
  expect(await counter.prints()).toBe(0);
  expect(await stock(m)).toEqual({ B1: 0 });
  expect(await salesOf(m)).toHaveLength(1);
  expect(await reportOf(drawer)).toMatchObject({ cashSales: 0, expectedCash: 500, sales: { saleCount: 0 } });
});

// US-06-10-AC2, US-06-10-AC3
test('E2E-14 a cashier counts the drawer without knowing the expected cash, explains the difference and prints the report', async ({ journey, page, counter }) => {
  const m = await medicine({ packPrice: 100, batches: [{ number: 'B1', expires: 300, units: 100 }] });
  const [cashier, manager] = [await journey.user('CASHIER'), await journey.user('MANAGER')];
  const drawer = await openDrawer(cashier, 300);
  await sell(cashier, drawer, 200, [line(m, 2)]);
  await sell(cashier, drawer, 100, [line(m, 1)], [card(100)]);
  expect(await reportOf(drawer)).toMatchObject({ type: 'X', cashSales: 200, expectedCash: 500, sales: { saleCount: 2 } });

  // Nothing on the screen or in an answer tells the cashier that 500.00 should be there.
  await journey.signIn(cashier.email);
  const seen: Promise<string>[] = [];
  page.on('response', (r) => void (r.url().includes('/cash-sessions') && seen.push(r.text().catch(() => ''))));
  await journey.menu('cashSessions').click();
  await expect(journey.text('cash:openingFloat')).toBeVisible();
  await expect(page.getByRole('main')).not.toContainText(figure('500.00'));
  await journey.link('cash:details').click();
  await expect(journey.text('cash:reportAfterClose')).toBeVisible();
  await expect(page.getByRole('main')).not.toContainText(figure('500.00'));
  const own = await send(cashier.token, 'GET', `/cash-sessions/${drawer}/report`);
  expect([own.status, own.code]).toEqual([403, 'IDENTITY.PERMISSION_DENIED']);

  // One note of 200, two of 100 and one of 50 are 450.00: 50.00 is missing.
  await journey.link('cash:close').click();
  const count = (value: string) => page.getByRole('textbox', { name: figure(value) });
  await count('200.00').fill('1');
  await count('100.00').fill('2');
  await count('50.00').fill('1');
  await expect(page.getByRole('status').filter({ hasText: journey.t('cash:total') })).toContainText(figure('450.00'));
  await journey.button('cash:closeNow').click();
  await expect(journey.text('cash:differs')).toBeVisible();
  await expect(page.getByRole('main')).not.toContainText(figure('500.00'));
  expect(await reportOf(drawer)).toMatchObject({ type: 'X', session: { status: 'Open' } });
  for (const answer of await Promise.all(seen)) expect(answer).not.toMatch(/expectedCash|variance"|cashSales/);

  await journey.field('cash:varianceNote').fill('Gave wrong change');
  await journey.button('cash:closeNow').click();
  await expect(journey.text('cash:messages.closed')).toBeVisible();
  const report = page.getByRole('article', { name: journey.t('cash:reports.Z') });
  await expect(report).toContainText(figure('500.00'));
  expect(await reportOf(drawer)).toMatchObject({ type: 'Z', expectedCash: 500, session: { status: 'Closed', closing: { countedCash: 450, variance: -50, varianceNote: 'Gave wrong change' } } });

  await journey.button('cash:printReceipt').click();
  const paper = await counter.printed();
  expect(paper.width).toBeCloseTo(72, 0);
  expect(paper.row(journey.t('cash:cashier'))).toBe(cashier.fullName);
  for (const [label, amount] of [['openingFloat', '300.00'], ['cashSales', '200.00'], ['expectedCash', '500.00'], ['countedCash', '450.00'], ['variance', '50.00'], ['saleCount', '2'], ['salesTotal', '300.00'], ['cardReceived', '100.00']]) {
    expect(paper.row(journey.t(`cash:${label}`)), label).toMatch(figure(amount));
  }
  expect(paper.row(journey.t('cash:varianceNote'))).toBe('Gave wrong change');

  // Managers hear about it, and nothing more can be sold on this drawer.
  const { items } = await ok<{ items: { type: string; entity: { id: string } | null }[] }>(manager.token, 'GET', '!/notifications');
  expect(items.filter((n) => n.entity?.id === drawer)).toHaveLength(1);
  expect((await trySale(cashier, drawer, 100, [line(m, 1)])).code).toBe('SALES.CASH_SESSION_NOT_OPEN');
  expect(await stock(m)).toEqual({ B1: 70 });
});
