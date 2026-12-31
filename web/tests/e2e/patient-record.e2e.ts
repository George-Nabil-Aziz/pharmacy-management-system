import { readFile } from 'node:fs/promises';
import { auditOf, cash, expect, line, medicine, ok, openDrawer, saleById, sell, send, test, verifiedPrescription } from './counter.ts';
import { lastName, ownerToken, unique } from './pharmacy.ts';

// US-07-08-AC1, US-07-08-AC2, US-07-09-AC1, US-07-09-AC2, US-07-09-AC5, US-07-10-AC1, US-07-10-AC4, US-07-10-AC5, US-07-11-AC1
test('E2E-40 a pharmacist records conditions and notes and reads the history; a cashier sees only the sales', async ({ journey, page, colleague }) => {
  const pharmacist = await journey.user('PHARMACIST');
  const [m, name] = [await medicine({ batches: [{ number: 'H1', expires: 400, units: 100 }] }), `Hala ${lastName()}`];
  const person = await ok<{ id: string }>(pharmacist.token, 'POST', '!/patients', { fullName: name, mobilePhone: `010${unique().slice(1)}`, birthYear: 1970 });
  const prescription = await verifiedPrescription(pharmacist, person.id, m, 20);
  const drawer = await openDrawer(pharmacist);
  const sale = await sell(pharmacist, drawer, 50, [line(m, 1, 'Pack', { prescriptionItemId: prescription.items[0].id })], [cash(50)], { patientId: person.id });
  await journey.signIn(pharmacist.email);
  await page.goto(`/patients/${person.id}`);

  // Without the consent nothing can be recorded.
  await journey.button('patients:conditions.open').click();
  await journey.button('patients:conditions.add').click();
  const dialog = page.getByRole('dialog');
  await journey.field('patients:conditions.name', dialog).fill('Hypertension');
  await dialog.locator('input[name=onsetYear]').fill('٢٠١٩');
  await journey.button('common:save', dialog).click();
  await expect(dialog.getByRole('alert')).toContainText(journey.t('errors:PATIENTS.CONSENT_REQUIRED'));
  // Esc and Cancel ask first, because something was typed.
  await dialog.locator('input[name=onsetYear]').press('Escape');
  await journey.button('common:unsaved.keep').click();
  await expect(journey.field('patients:conditions.name', dialog)).toHaveValue('Hypertension');
  await journey.button('common:cancel', dialog).click();
  await journey.button('common:unsaved.discard').click();
  await expect(dialog).toBeHidden();
  await page.getByRole('button', { name: `${journey.t('patients:consents.record.Granted')}: ${journey.t('patients:consents.purposes.MedicalDataStorage')}` }).click();
  await journey.button('common:save', dialog).click();
  await expect(dialog).toBeHidden();
  await journey.button('patients:conditions.add').click();
  await journey.field('patients:conditions.name', dialog).fill('Hypertension');
  await dialog.locator('input[name=onsetYear]').fill('٢٠١٩');
  await journey.button('common:save', dialog).click();
  const conditions = page.getByRole('table', { name: journey.t('patients:conditions.title') });
  await expect(conditions).toContainText('Hypertension');
  await conditions.getByRole('button', { name: journey.t('patients:changeStatusOf', { name: 'Hypertension' }) }).click();
  await journey.field('common:reason', dialog).fill('Pressure is normal again');
  await journey.button('common:save', dialog).click();
  await expect(conditions).toContainText(journey.t('patients:conditions.statuses.Resolved'));

  await journey.button('patients:notes.open').click();
  await journey.button('patients:notes.add').click();
  await journey.field('patients:note', dialog).fill('Prefers syrups');
  await journey.button('common:save', dialog).click();
  await page.getByRole('listitem').filter({ hasText: 'Prefers syrups' }).getByRole('button').click();
  await journey.field('patients:note', dialog).fill('Tablets are fine too');
  await journey.button('common:save', dialog).click();
  await expect(page.getByRole('listitem').filter({ hasText: 'Prefers syrups' })).toContainText(journey.t('patients:notes.amended'));
  await expect(page.getByRole('listitem').filter({ hasText: 'Tablets are fine too' })).toContainText(journey.t('patients:notes.amendment'));

  await journey.button('patients:history.openMedications').click();
  const past = page.getByRole('table', { name: journey.t('patients:history.medications') });
  await expect(past).toContainText(m.name);
  await expect(past.getByRole('link', { name: sale.invoiceNumber })).toBeVisible();
  await journey.button('patients:history.openPrescriptions').click();
  await expect(page.getByRole('table', { name: journey.t('prescriptions:title') }).getByRole('link', { name: prescription.number })).toBeVisible();

  // Every look at medical data is in the log.
  const log = await ok<{ items: { dataCategories: string[]; userName: string }[] }>(await ownerToken(), 'GET', `!/patients/${person.id}/access-logs?limit=100`);
  expect(new Set(log.items.filter((e) => e.userName === pharmacist.fullName).flatMap((e) => e.dataCategories))).toEqual(new Set(['Conditions', 'Notes', 'MedicationHistory', 'Prescriptions', 'AllergyStatus', 'Allergies']));

  const other = await colleague();
  const cashier = await journey.user('CASHIER');
  await other.journey.signIn(cashier.email);
  await other.page.goto(`/patients/${person.id}`);
  await expect(other.page.getByRole('table', { name: journey.t('patients:history.purchases') })).toContainText(sale.invoiceNumber);
  for (const key of ['conditions.open', 'notes.open', 'history.openMedications', 'history.openPrescriptions', 'requests.anonymize']) await expect(other.journey.button(`patients:${key}`)).toHaveCount(0);
  await expect(other.page.getByText('Hypertension')).toHaveCount(0);
  expect((await send(cashier.token, 'GET', `!/patients/${person.id}/medication-history`)).status).toBe(403);
});

// US-07-13-AC3, US-07-13-AC4, US-07-16-AC1, US-07-16-AC2, US-07-17-AC1, US-07-17-AC2, US-07-17-AC4, US-07-17-AC5
test('E2E-41 the owner records a national ID, gives the patient a copy of the data and then anonymizes the patient', async ({ journey, page }) => {
  test.setTimeout(150_000); // the copy is made by a job
  const token = await ownerToken();
  const settings = await send(token, 'GET', '!/settings/organization');
  // Already on in the other language: then the settings stay as they are. Nobody switches it off.
  await send(token, 'PATCH', '!/settings/organization', { values: { CollectNationalId: true } }, settings.etag);
  const [owner, m, name, phone] = [await journey.user('OWNER'), await medicine({ batches: [{ number: 'A1', expires: 400, units: 100 }] }), `Amira ${lastName()}`, `010${unique().slice(1)}`];
  await journey.signIn(owner.email);
  await page.goto('/patients/new');
  await journey.field('patients:fullName').fill(name);
  await page.locator('input[name=mobilePhone]').fill(phone);
  await page.locator('input[name=nationalId]').fill('٢٩٠٠١٠١١٢٣٤٥٦٧');
  await journey.button('patients:create').click();
  await expect(page.getByText('••••••••••4567')).toBeVisible();
  await expect(page.getByText('29001011234567')).toHaveCount(0);
  await journey.button('patients:nationalIdShow').click();
  await expect(page.getByText('29001011234567')).toBeVisible();

  const id = page.url().split('/').at(-1)!;
  const { patientCode } = await ok<{ patientCode: string }>(token, 'GET', `!/patients/${id}`);
  const sale = await sell(owner, await openDrawer(owner), 50, [line(m, 1)], [cash(50)], { patientId: id });

  const dialog = page.getByRole('dialog');
  await journey.button('patients:requests.export').click();
  await journey.button('patients:requests.exportConfirm', dialog).click();
  await journey.link('exports:open').click();
  const file = page.getByRole('row').filter({ hasText: journey.t('exports:kinds.patientData') });
  const download = file.getByRole('button');
  await expect(download).toBeVisible({ timeout: 90_000 });
  const saved = page.waitForEvent('download');
  await download.click();
  expect((await saved).suggestedFilename()).toBe(`${patientCode}.json`);
  const copy = JSON.parse(await readFile(await (await saved).path(), 'utf8')) as { demographics: { fullName: string; nationalId: string }; medicationHistory: { saleNumber: string }[] };
  expect([copy.demographics.fullName, copy.demographics.nationalId, copy.medicationHistory[0].saleNumber]).toEqual([name, '29001011234567', sale.invoiceNumber]);

  await page.goto(`/patients/${id}`);
  await journey.button('patients:requests.anonymize').click();
  await dialog.locator('input[name=confirmationCode]').fill('PAT-999999');
  await dialog.locator('textarea[name=reason]').fill('Asked in writing');
  await journey.button('patients:requests.anonymizeConfirm', dialog).click();
  await expect(dialog.getByText(journey.t('errors:PATIENTS.ANONYMIZE_CONFIRMATION_MISMATCH'))).toBeVisible();
  await dialog.locator('input[name=confirmationCode]').fill(patientCode);
  await journey.button('patients:requests.anonymizeConfirm', dialog).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(journey.t('patients:anonymizedPatient'));
  await expect(page.getByText(name)).toHaveCount(0);
  await expect(page.getByText(/4567/)).toHaveCount(0);

  expect(await saleById(sale.id)).toMatchObject({ totalAmount: 50, patient: { id, fullName: 'Anonymized patient' } });
  expect(await auditOf(id)).toContain('PATIENTS.ANONYMIZED');
  expect(await ok(token, 'GET', `!/patients?phone=${phone}&includeInactive=true`)).toMatchObject({ totalCount: 0 });
  await page.goto('/exports');
  await expect(file).toContainText(journey.t('exports:statuses.Expired'));
});

// US-03-13-AC1, US-03-13-AC3, US-06-01-AC5
test('E2E-42 a pharmacist links an alternative that has the same composition, and the point of sale shows it when the medicine is out of stock', async ({ journey, page, counter }) => {
  const token = await ownerToken();
  const [wanted, other] = [await medicine({ packPrice: 40 }), await medicine({ packPrice: 35, batches: [{ number: 'B1', expires: 400, units: 30 }] })];
  const { id: ingredientId } = await ok<{ id: string }>(token, 'POST', '!/catalog/active-ingredients', { nameEn: `Ingredient ${unique()}` });
  for (const m of [wanted, other]) {
    const { etag } = await send(token, 'GET', `!/catalog/medicines/${m.id}`);
    await ok(token, 'PUT', `!/catalog/medicines/${m.id}/ingredients`, [{ activeIngredientId: ingredientId, strengthValue: 500, strengthUnit: 'mg', sortOrder: 1 }], etag);
  }
  const pharmacist = await journey.user('PHARMACIST');
  await openDrawer(pharmacist);
  await journey.signIn(pharmacist.email);
  await page.goto(`/catalog/medicines/${wanted.id}`);
  await journey.button('catalog:alternatives.suggest').click();
  await page.getByRole('button', { name: journey.t('catalog:alternatives.linkOf', { name: other.name }), exact: true }).click();
  await journey.button('common:save', page.getByRole('dialog')).click();
  await expect(page.getByRole('table', { name: journey.t('catalog:alternatives.title') })).toContainText(other.name);

  await counter.open();
  await counter.find(counter.search(), wanted.name);
  await page.keyboard.press('Enter'); // it cannot be added, but it can be chosen
  await expect(journey.text('pos:alternatives.title')).toBeVisible();
  await expect(counter.lines(other)).toHaveCount(0);
  await page.getByRole('button', { name: journey.t('pos:alternatives.addOf', { name: other.name }), exact: true }).click();
  await expect(counter.lines(other)).toHaveCount(1);
});
