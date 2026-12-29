import { expect, ingredient, medicine, ok, openDrawer, patient, prescriptionById, send, stock, test, type Prescription } from './counter.ts';
import { lastName, ownerToken, unique } from './pharmacy.ts';

/** Both are off until the legal questions are answered; this pharmacy uses them. Another run can change the settings at the same moment. */
async function allowSubstitutesAndRefills(): Promise<void> {
  const token = await ownerToken();
  const values = { AllowGenericSubstitution: true, AllowPrescriptionRefills: true };
  await expect(async () => {
    const settings = await send(token, 'GET', '!/settings/organization');
    expect((await send(token, 'PATCH', '!/settings/organization', { values }, settings.etag)).status).toBe(200);
  }).toPass();
}

// US-08-17-AC1, AC2, AC3, US-08-16-AC1, AC2, AC7 (TS-08-097), US-06-15-AC1, US-08-18-AC1, US-08-19-AC1, US-06-30-AC1
test('E2E-60 a known allergy, a substitute from a picked batch, its label and a refill', async ({ journey, page, counter }) => {
  await allowSubstitutesAndRefills();
  const substance = await ingredient(`Amoxicillin ${unique()}`);
  const prescribed = await medicine({ name: 'Amoxil', packPrice: 65, prescriptionClass: 'PrescriptionOnly', ingredientId: substance });
  const substitute = await medicine({ name: 'Flumox', packPrice: 50, prescriptionClass: 'PrescriptionOnly', batches: [{ number: 'F1', expires: 200, units: 50 }, { number: 'F2', expires: 400, units: 50 }] });
  const pharmacist = await journey.user('PHARMACIST');
  const person = await patient(pharmacist, substance);
  await openDrawer(pharmacist);
  const { id, number } = await ok<Prescription>(pharmacist.token, 'POST', '/prescriptions', {
    patientId: person.id,
    prescriber: { fullName: `Dr. Samir ${lastName()}` },
    prescriptionDate: new Date(Date.now()).toISOString().slice(0, 10),
    refillsAllowed: 1,
    items: [{ medicineId: prescribed.id, prescribedQuantity: 20, prescribedUnit: 'BaseUnit', dosage: 'كبسولة واحدة', frequency: 'كل 8 ساعات', route: 'Oral', instructions: 'بعد الأكل، لمدة أسبوع كامل حتى لو تحسنت الحالة' }],
  });
  await ok(pharmacist.token, 'POST', `/prescriptions/${id}/submit`, {}, (await send(pharmacist.token, 'GET', `/prescriptions/${id}`)).etag);
  await journey.signIn(pharmacist.email);

  // The allergy is known, so the verification waits for a reason.
  await journey.menu('prescriptions').click();
  await page.getByRole('link', { name: number }).click();
  await journey.link('prescriptions:verify.open').click();
  await expect(journey.text('prescriptions:alerts.disclaimer')).toBeVisible();
  for (const check of await page.getByRole('main').getByRole('checkbox').all()) await check.check();
  await journey.button('prescriptions:verify.confirm').click();
  await expect(journey.text('errors:PRESCRIPTIONS.ALERT_OVERRIDE_REQUIRED')).toBeVisible();
  await page.getByRole('button', { name: journey.t('prescriptions:alerts.acknowledgeOf', { name: prescribed.name }) }).click();
  await journey.field('common:reason', counter.dialog()).fill('She took it last month without a reaction');
  await journey.button('prescriptions:alerts.acknowledge', counter.dialog()).click();
  await expect(page.getByText('She took it last month without a reaction')).toBeVisible();
  await journey.button('prescriptions:verify.confirm').click();
  await expect(journey.text('prescriptions:messages.verified')).toBeVisible();

  // The prescribed medicine is out of stock; the catalog lists no alternative.
  await page.getByRole('button', { name: journey.t('prescriptions:substitution.recordOf', { name: prescribed.name }) }).click();
  await (await counter.find(journey.field('prescriptions:substitution.medicine', counter.dialog()), substitute.name)).click();
  await expect(journey.text('prescriptions:substitution.notListed')).toBeVisible();
  await journey.field('prescriptions:substitution.quantity', counter.dialog()).fill('20');
  await journey.field('prescriptions:substitution.reason', counter.dialog()).selectOption('OutOfStock');
  await journey.field('prescriptions:substitution.consent', counter.dialog()).check();
  await journey.button('prescriptions:substitution.save', counter.dialog()).click();
  await expect(page.getByText(journey.t('prescriptions:substitution.given', { given: 0, quantity: 20 }))).toBeVisible();

  // The patient already holds a box of the later batch.
  await journey.link('prescriptions:dispensing.open').click();
  await expect(journey.text('pos:prescription.substitute')).toBeVisible();
  await journey.button('pos:prescription.add', counter.dialog()).click();
  const row = counter.lines(substitute);
  await expect(counter.quantity(row, substitute)).toHaveValue('2');
  await page.getByRole('button', { name: journey.t('pos:batch.chooseOf', { name: substitute.name }) }).click();
  await counter.dialog().getByRole('radio', { name: /F2/ }).check();
  await journey.field('pos:batch.reason', counter.dialog()).fill('Box from the shelf');
  await journey.button('pos:batch.save', counter.dialog()).click();
  await expect(row).toContainText('F2');
  await counter.takeCash('100');
  const sale = await counter.completeSale();
  expect(await stock(substitute)).toEqual({ F1: 50, F2: 30 });
  const dispensed = await prescriptionById(id);
  expect(dispensed).toMatchObject({ status: 'FullyDispensed', items: [{ medicineId: prescribed.id, remainingQuantityBaseUnits: 0 }], dispensingRecords: [{ batchNumber: 'F2', quantityBaseUnits: 20 }] });
  const snapshot = JSON.stringify(await ok(pharmacist.token, 'GET', `/sales/${sale.id}/einvoice-snapshot`));
  expect(snapshot).toContain(sale.invoiceNumber);
  expect(snapshot).not.toContain(person.name);

  // Labels: exactly 50 x 30 mm, nothing cut off, and the printer gets one page for each.
  await journey.link('doseLabels:open', counter.completed()).click();
  await page.getByLabel(journey.t('doseLabels:language')).selectOption('both');
  const labels = page.getByRole('region', { name: journey.t('doseLabels:open') }).locator('.label');
  await expect(labels.first()).toContainText('بالفم');
  await expect(labels.first()).toContainText('By mouth');
  for (const text of [person.name, number, 'كبسولة واحدة']) await expect(labels.first()).toContainText(text);
  expect(await labels.count()).toBeGreaterThan(1); // the text is too long for one, so it is printed completely on the next
  await expect(labels.nth(1)).toContainText('حتى لو تحسنت الحالة');
  for (const label of await labels.all()) {
    const size = await label.evaluate((e) => ({ width: (e.getBoundingClientRect().width * 25.4) / 96, height: (e.getBoundingClientRect().height * 25.4) / 96, inside: e.scrollHeight <= e.clientHeight + 1 && e.scrollWidth <= e.clientWidth + 1 }));
    expect(size.width).toBeCloseTo(50, 0);
    expect(size.height).toBeCloseTo(30, 0);
    expect(size.inside, 'the text stays on its label').toBe(true);
  }
  const before = await counter.prints();
  await journey.button('doseLabels:print').click();
  expect(await counter.prints()).toBe(before + 1);
  await page.evaluate("void window.dispatchEvent(new Event('afterprint'))");

  // Next month: the same once more, decided anew.
  await journey.menu('prescriptions').click();
  await page.getByRole('link', { name: number }).click();
  await journey.button('prescriptions:refills.start').click();
  await journey.button('prescriptions:refills.start', counter.dialog()).click();
  await expect(journey.text('prescriptions:messages.refilled')).toBeVisible();
  const visits = page.getByRole('table', { name: journey.t('prescriptions:dispensing.title') });
  await expect(visits).toContainText(journey.t('prescriptions:dispensing.firstFill'));
  await expect(visits).toContainText(substitute.name);
  expect(await prescriptionById(id)).toMatchObject({ status: 'Verified', refillsUsed: 1, items: [{ remainingQuantityBaseUnits: 20 }] });
});
