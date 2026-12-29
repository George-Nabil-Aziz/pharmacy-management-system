import { cash, expect, figure, ingredient, line, medicine, ok, openDrawer, patient, PICTURE, prescriptionById, recordAllergy, registerOf, saleById, stock, test, traces, trySale, verifiedPrescription, type Counter, type Medicine } from './counter.ts';
import { Journey, ownerToken, unique, lastName } from './pharmacy.ts';

// CS-04, US-08-03-AC2, US-08-12-AC2, US-06-25-AC3, US-06-27-AC2, US-06-27-AC3, US-07-07-AC5; the second visit is on the same day
test('E2E-11 a prescription with a picture is registered, verified and dispensed in two visits to a patient with an allergy', async ({ journey, page, counter, colleague }) => {
  const substance = await ingredient(`Amoxicillin ${unique()}`);
  const m = await medicine({
    name: 'Amoxil', packSize: 10, packPrice: 65, prescriptionClass: 'PrescriptionOnly', ingredientId: substance,
    batches: [{ number: 'B1', expires: 200, units: 35 }, { number: 'B2', expires: 400, units: 100 }],
  });
  const [pharmacist, second] = [await journey.user('PHARMACIST'), await journey.user('PHARMACIST')];
  const person = await patient(pharmacist);
  const drawer = await openDrawer(pharmacist);
  await openDrawer(second);
  await journey.signIn(pharmacist.email);

  await journey.menu('prescriptions').click();
  await journey.link('prescriptions:new').click();
  await (await counter.find(journey.field('prescriptions:patientOptional'), person.name)).click();
  await journey.field('prescriptions:prescriberKind').selectOption('new');
  const doctor = `Dr. Mona Adel ${lastName()}`;
  await journey.field('prescriptions:prescribers.fullName').fill(doctor);
  await (await counter.find(journey.field('prescriptions:item.medicine'), m.name)).click();
  await journey.field('prescriptions:item.quantity').fill('60');
  await journey.field('prescriptions:item.unit').selectOption('BaseUnit');
  await journey.button('prescriptions:create').click();
  await expect(journey.text('prescriptions:messages.created')).toBeVisible();
  const id = page.url().split('/').pop()!;
  const prescription = await prescriptionById(id);
  expect(prescription).toMatchObject({ status: 'Draft', prescriberNameSnapshot: doctor, items: [{ remainingQuantityBaseUnits: 60 }] });
  expect(prescription.number).toMatch(/^CAI01-RX-\d{4}-\d{6}$/);
  expect(await ok(pharmacist.token, 'GET', `!/prescribers?q=${encodeURIComponent(doctor)}`)).toMatchObject({ items: [{ id: prescription.prescriberId, fullName: doctor }] });

  await page.getByLabel(journey.t('prescriptions:attachments.chooseFile'), { exact: true }).setInputFiles({ name: 'prescription.png', mimeType: 'image/png', buffer: PICTURE });
  await expect(journey.button('prescriptions:attachments.show').or(page.getByRole('button', { name: journey.t('prescriptions:attachments.show') })).first()).toBeVisible();
  await journey.button('prescriptions:submit').click();
  await journey.button('prescriptions:submit', counter.dialog()).click();
  await expect(journey.text('prescriptions:messages.submitted')).toBeVisible();

  // Not before every point is confirmed.
  await journey.link('prescriptions:verify.open').click();
  await expect(page.getByRole('img', { name: journey.t('prescriptions:attachments.pictureOf', { number: prescription.number }) })).toBeVisible();
  await journey.button('prescriptions:verify.confirm').click();
  await expect(journey.text('errors:PRESCRIPTIONS.CHECKLIST_INCOMPLETE')).toBeVisible();
  const checks = page.getByRole('main').getByRole('checkbox');
  await expect(checks).toHaveCount(4); // the item, the prescriber, the patient and the picture
  for (const check of await checks.all()) await check.check();
  await journey.button('prescriptions:verify.confirm').click();
  await expect(journey.text('prescriptions:messages.verified')).toBeVisible();
  expect((await prescriptionById(id)).status).toBe('Verified');

  // She tells about her allergy after the verification, so it is asked at the counter (E2E-60 has one that is known before).
  await recordAllergy(pharmacist, person.id, substance);

  // First visit: the patient takes 30 of the 60 tablets.
  const itemId = prescription.items[0].id;
  await journey.link('prescriptions:dispensing.open').click();
  await dispense(counter, m, '30');
  await expect(counter.payButton()).toBeDisabled();
  const before = await traces(drawer, m);
  const unseen = await trySale(pharmacist, drawer, 195, [line(m, 30, 'BaseUnit', { prescriptionItemId: itemId })]);
  expect([unseen.status, unseen.code]).toEqual([422, 'PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED']);
  expect(await traces(drawer, m)).toEqual(before);
  await acknowledge(counter);
  await counter.takeCash('200');
  const first = await counter.completeSale();
  const arabic = new Journey(page, 'ar');
  const receipt = await counter.printed();
  expect(receipt.row(arabic.t('invoice:patient'))).toBe(person.name);
  expect(receipt.row(arabic.t('invoice:prescription'))).toBe(prescription.number);
  expect(receipt.text.split(arabic.t('invoice:remainingTitle'))[1]).toMatch(figure('30'));
  expect(receipt.text).not.toContain('Rash');
  expect(first).toMatchObject({ totalAmount: 195, patient: { id: person.id } });
  const partly = await prescriptionById(id);
  expect(partly).toMatchObject({ status: 'PartiallyDispensed', items: [{ dispensedQuantityBaseUnits: 30, remainingQuantityBaseUnits: 30 }] });
  expect(partly.dispensingRecords).toMatchObject([{ batchNumber: 'B1', quantityBaseUnits: 30, pharmacistUserId: pharmacist.id, saleNumber: first.invoiceNumber }]);
  expect(partly.history).toContainEqual(expect.objectContaining({ fromStatus: 'Verified', toStatus: 'PartiallyDispensed' }));
  const log = JSON.stringify(await ok(await ownerToken(), 'GET', `!/patients/${person.id}/access-logs`));
  expect(log).toContain('AllergyCheck');

  // 31 would be one too many.
  const matches = await ok<{ matches: { medicineId: string; allergyId: string }[] }>(second.token, 'POST', `/patients/${person.id}/allergy-checks`, { medicineIds: [m.id], acknowledgements: [] });
  const allergyAcknowledgements = matches.matches.map(({ medicineId, allergyId }) => ({ medicineId, allergyId, reasonCode: 'PrescriberConfirmed', reasonText: null }));
  const tooMany = await trySale(pharmacist, drawer, 201.5, [line(m, 31, 'BaseUnit', { prescriptionItemId: itemId })], [cash(300)], { allergyAcknowledgements });
  expect([tooMany.status, tooMany.code]).toEqual([422, 'SALES.PRESCRIPTION_QUANTITY_EXCEEDED']);

  // Second visit, with another pharmacist, who finds it by its number. Five tablets of the first batch are left.
  const next = await colleague();
  await next.journey.signIn(second.email);
  await next.open();
  await next.journey.button('pos:prescription.open').click();
  await next.journey.field('pos:prescription.number', next.dialog()).fill(prescription.number);
  await next.journey.button('pos:prescription.find', next.dialog()).click();
  await next.dialog().getByRole('button', { name: prescription.number }).click();
  await dispense(next, m);
  await expect(next.quantity(next.lines(m), m)).toHaveValue('3'); // whole packs of 10 are suggested
  await acknowledge(next);
  await next.takeCash('195');
  const last = await next.completeSale();
  expect((await next.printed()).text).not.toContain(arabic.t('invoice:remainingTitle'));
  const done = await prescriptionById(id);
  expect(done).toMatchObject({ status: 'FullyDispensed', items: [{ dispensedQuantityBaseUnits: 60, remainingQuantityBaseUnits: 0 }] });
  expect(done.dispensingRecords.map((r) => [r.saleNumber, r.batchNumber, r.quantityBaseUnits, r.pharmacistUserId])).toEqual(
    expect.arrayContaining([[first.invoiceNumber, 'B1', 30, pharmacist.id], [last.invoiceNumber, 'B1', 5, second.id], [last.invoiceNumber, 'B2', 25, second.id]]),
  );
  expect(done.dispensingRecords).toHaveLength(3);
  expect(await stock(m)).toEqual({ B1: 0, B2: 75 });
  expect((await saleById(last.id)).totalAmount).toBe(195);

  // The first pharmacist sees both visits.
  await journey.menu('prescriptions').click();
  await page.getByRole('link', { name: prescription.number }).click();
  await expect(page.getByRole('heading', { name: prescription.number })).toBeVisible();
  await expect(journey.text('prescriptions:statuses.FullyDispensed').first()).toBeVisible();
  const visits = page.getByRole('table', { name: journey.t('prescriptions:dispensing.title') });
  for (const text of [first.invoiceNumber, last.invoiceNumber, pharmacist.fullName, second.fullName]) await expect(visits.getByText(text).first()).toBeVisible();
  await expect(journey.link('prescriptions:dispensing.open')).toHaveCount(0);
});

/** Takes over what remains of the prescription, or less. */
async function dispense(counter: Counter, m: Medicine, units?: string): Promise<void> {
  await counter.journey.button('pos:prescription.add', counter.dialog()).click();
  const row = counter.lines(m);
  await expect(row).toHaveCount(1);
  if (!units) return;
  await counter.unit(row, m).selectOption('BaseUnit');
  await counter.quantity(row, m).fill(units);
}

/** The warning names the reaction, because a pharmacist may read it, and asks for a reason. */
async function acknowledge({ journey, page, dialog }: Counter): Promise<void> {
  const warning = page.getByRole('alert').filter({ hasText: journey.t('pos:allergy.title') });
  await expect(warning).toContainText('Rash');
  await journey.button('pos:allergy.acknowledge', warning).click();
  await journey.field('pos:allergy.reason', dialog()).selectOption('PrescriberConfirmed');
  await journey.button('pos:allergy.confirm', dialog()).click();
  await expect(journey.text('pos:allergy.acknowledged')).toBeVisible();
}

// CS-13, US-08-13-AC1, US-06-26-AC3
test('E2E-12 a cashier sells neither a prescription medicine without a prescription nor a controlled one', async ({ journey, page, counter }) => {
  const [cashier, pharmacist] = [await journey.user('CASHIER'), await journey.user('PHARMACIST')];
  const batches = [{ number: 'B1', expires: 300, units: 100 }];
  const free = await medicine({ packPrice: 20, batches });
  const onPrescription = await medicine({ name: 'Amoxil', packPrice: 65, prescriptionClass: 'PrescriptionOnly', batches });
  const controlled = await medicine({ name: 'Tramal', packPrice: 90, prescriptionClass: 'Controlled', batches });
  const person = await patient(pharmacist);
  const prescription = await verifiedPrescription(pharmacist, person.id, controlled, 10);
  const drawer = await openDrawer(cashier);
  const before = await traces(drawer, free, onPrescription, controlled);
  await journey.signIn(cashier.email);
  await counter.open();
  await expect(journey.button('pos:prescription.open')).toHaveCount(0);

  await counter.add(free);
  await expect(counter.payButton()).toBeEnabled();
  for (const [m, badge, refusal] of [[onPrescription, 'pos:prescriptionOnly', 'errors:SALES.PRESCRIPTION_REQUIRED'], [controlled, 'pos:controlled', 'errors:SALES.CONTROLLED_DISPENSE_FORBIDDEN']] as const) {
    await counter.add(m);
    await expect(counter.lines(m).getByText(journey.t(badge), { exact: true })).toBeVisible();
    await expect(counter.lines(m).getByText(journey.t('pos:prescriptionRequired'), { exact: true })).toBeVisible();
    await expect(counter.totals()).toContainText(journey.t(refusal));
    await expect(counter.payButton()).toBeDisabled();
    await page.keyboard.press('F9');
    await expect(counter.dialog()).toHaveCount(0);
    await journey.page.getByRole('button', { name: journey.t('pos:removeOf', { name: m.name }) }).click();
    await expect(counter.payButton()).toBeEnabled();
  }

  // The server refuses it as well, also with the prescription that a pharmacist has verified.
  const without = await trySale(cashier, drawer, 85, [line(onPrescription, 1), line(free, 1)]);
  expect([without.status, without.code, without.body.errors]).toEqual([422, 'SALES.PRESCRIPTION_REQUIRED', { 'lines[0].prescriptionItemId': ['PRESCRIPTIONS.PRESCRIPTION_REQUIRED'] }]);
  const plain = await trySale(cashier, drawer, 90, [line(controlled, 1)]);
  expect([plain.status, plain.code]).toEqual([403, 'SALES.CONTROLLED_DISPENSE_FORBIDDEN']);
  const linked = await trySale(cashier, drawer, 90, [line(controlled, 1, 'Pack', { prescriptionItemId: prescription.items[0].id })], undefined, { patientId: person.id });
  expect(linked.status).toBe(403);
  expect(await traces(drawer, free, onPrescription, controlled)).toEqual(before);
  expect((await prescriptionById(prescription.id)).status).toBe('Verified');
  expect(await registerOf(controlled)).toEqual([]);

  // On the page of the prescription there is nothing to dispense with either; what is left in the cart can be sold.
  await journey.menu('prescriptions').click();
  await page.getByRole('link', { name: prescription.number }).click();
  await expect(page.getByRole('heading', { name: prescription.number })).toBeVisible();
  await expect(journey.link('prescriptions:dispensing.open')).toHaveCount(0);
  await counter.open();
  await counter.takeCash('20');
  await counter.completeSale();
  expect(await stock(free)).toEqual({ B1: 90 });
});
