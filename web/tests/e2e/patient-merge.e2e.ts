import { cash, expect, line, medicine, ok, openDrawer, sell, send, test } from './counter.ts';
import { lastName, ownerToken, unique } from './pharmacy.ts';

// US-07-14-AC1, US-07-14-AC2, US-07-14-AC4, US-07-15-AC1, US-07-15-AC2, US-07-15-AC3, US-07-12-AC1, US-07-12-AC3
test('E2E-70 a patient who was registered twice is found, compared and merged, and the point of sale knows the allergy of both files', async ({ journey, page, counter }) => {
  const token = await ownerToken();
  const [m, family, phone] = [await medicine({ batches: [{ number: 'D1', expires: 400, units: 100 }] }), lastName(), `010${unique().slice(1)}`];
  const { id: ingredientId } = await ok<{ id: string }>(token, 'POST', '!/catalog/active-ingredients', { nameEn: `Ingredient ${unique()}` });
  const { etag } = await send(token, 'GET', `!/catalog/medicines/${m.id}`);
  await ok(token, 'PUT', `!/catalog/medicines/${m.id}/ingredients`, [{ activeIngredientId: ingredientId, strengthValue: 500, strengthUnit: 'mg', sortOrder: 1 }], etag);
  const [first, second] = [`Hoda ${family}`, `Huda ${family}`];
  const old = await ok<{ id: string; patientCode: string }>(token, 'POST', '!/patients', { fullName: first, mobilePhone: phone, birthYear: 1964 });
  await ok(token, 'POST', `!/patients/${old.id}/consents`, { purpose: 'MedicalDataStorage', status: 'Granted', method: 'Verbal' });
  await ok(token, 'POST', `!/patients/${old.id}/allergies`, { activeIngredientId: ingredientId, severity: 'Severe', source: 'PatientReported', reaction: 'Rash' });
  const owner = await journey.user('OWNER');
  const sale = await sell(owner, await openDrawer(owner), 50, [line(await medicine({ batches: [{ number: 'D2', expires: 400, units: 100 }] }), 1)], [cash(50)], { patientId: old.id });

  // The same person again, with another spelling. Somebody insists that it is somebody else.
  await journey.signIn(owner.email);
  await page.goto('/patients/new');
  await journey.field('patients:fullName').fill(second);
  await page.locator('input[name=mobilePhone]').fill(phone);
  await journey.button('patients:create').click();
  await expect(page.getByRole('alert')).toContainText(journey.t('errors:PATIENTS.POSSIBLE_DUPLICATE'));
  await expect(page.getByText(old.patientCode)).toBeVisible();
  await expect(page.getByRole('main').getByText(phone.slice(1))).toHaveCount(0);
  await journey.button('patients:duplicates.confirm').click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(second);
  const id = page.url().split('/').at(-1)!;

  // The list of possible duplicates leads to the comparison.
  await page.goto('/patients/duplicates');
  const pair = page.getByRole('row').filter({ hasText: first }).filter({ hasText: second });
  await expect(pair).toContainText(journey.t('patients:duplicates.reasons.SamePhone'));
  await pair.getByRole('link', { name: journey.t('patients:merge.compare') }).click();
  await expect(page.getByRole('columnheader', { name: journey.t('patients:merge.stays') })).toBeVisible();
  if (!page.url().includes(`/patients/${id}/merge`)) await journey.link('patients:merge.swap').click();
  await expect(page).toHaveURL(new RegExp(`/patients/${id}/merge`));
  await expect(page.getByRole('row').filter({ hasText: second })).toContainText(first);
  await expect(page.getByText(journey.t('patients:merge.final'))).toBeVisible();
  await journey.field('common:reason').fill('Registered twice at the counter');
  await journey.button('patients:merge.submit').click();

  // One file with everything; the consent has to be asked for again.
  await expect(page.getByText(journey.t('patients:messages.merged'))).toBeVisible();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(second);
  await expect(page.getByRole('region', { name: journey.t('patients:merge.records') })).toContainText(first);
  await expect(page.getByRole('table', { name: journey.t('patients:history.purchases') })).toContainText(sale.invoiceNumber);
  await journey.button('patients:timeline.open').click();
  const timeline = page.getByRole('table', { name: journey.t('patients:timeline.title') });
  await expect(timeline.getByRole('row').filter({ hasText: journey.t('patients:timeline.types.PatientMerged') })).toContainText(old.patientCode);
  await expect(timeline.getByRole('row').filter({ hasText: journey.t('patients:timeline.types.AllergyRecorded') })).toContainText(old.patientCode);
  await journey.field('patients:timeline.show').selectOption('Sale');
  await expect(timeline.getByRole('link', { name: sale.invoiceNumber })).toBeVisible();
  await expect(timeline.getByRole('row')).toHaveCount(2);
  await page.goto(`/patients/${old.id}`);
  await expect(page).toHaveURL(new RegExp(`/patients/${id}$`));
  await expect(page.getByText(journey.t('patients:messages.openedMerged'))).toBeVisible();

  // The new file had no allergy; the point of sale warns now.
  await counter.open();
  await counter.find(counter.search(), m.name);
  await page.keyboard.press('Enter');
  await expect(counter.lines(m)).toHaveCount(1);
  await page.getByRole('combobox', { name: journey.t('pos:patient.find') }).fill(second);
  await page.getByRole('option', { name: new RegExp(second) }).click();
  await expect(page.getByRole('heading', { name: journey.t('pos:allergy.title') })).toBeVisible();
});
