import { figure, ok, openDrawer, PICTURE, reportOf, expect, test } from './counter.ts';
import { unique } from './pharmacy.ts';

// US-09-14-AC1, US-09-15-AC1, AC2, US-09-07-AC1
test('E2E-29 a manager pays an expense from the own drawer, keeps the receipt, takes it back, and the reports know both', async ({ journey, page }) => {
  const manager = await journey.user('MANAGER');
  const number = unique();
  const [nameAr, nameEn] = [`كهرباء ${number}`, `Electricity ${number}`];
  const dialog = page.getByRole('dialog');
  await journey.signIn(manager.email);

  await journey.menu('expenses').click();
  await journey.link('expenses:categories.title').click();
  await journey.button('expenses:categories.add').click();
  await journey.field('expenses:categories.nameAr', dialog).fill(nameAr);
  await journey.field('expenses:categories.nameEn', dialog).fill(nameEn);
  await journey.button('common:save', dialog).click();
  await expect(page.getByRole('row').filter({ hasText: nameEn })).toBeVisible();

  // Without an open session the drawer cannot pay.
  await journey.menu('expenses').click();
  await journey.link('expenses:new').click();
  await expect(page.getByRole('heading', { level: 1, name: journey.t('expenses:new') })).toBeVisible(); // the list has a filter with the same label as the category
  await journey.field('expenses:category').selectOption(journey.language === 'ar' ? nameAr : nameEn);
  await page.getByLabel(journey.t('expenses:amountInput', { currency: 'EGP' })).fill('125.50');
  await journey.field('expenses:source').selectOption('CashDrawer');
  await journey.field('expenses:description').fill(`Bill ${number}`);
  await journey.button('expenses:record').click();
  await expect(page.getByRole('alert')).toContainText(journey.t('errors:FINANCE.CASH_SESSION_NOT_OPEN'));

  const drawer = await openDrawer(manager, 500);
  await journey.button('expenses:record').click();
  await expect(journey.text('expenses:messages.recorded')).toBeVisible();
  expect(await reportOf(drawer)).toMatchObject({ expensePayouts: 125.5, cashOut: 0, expectedCash: 374.5 });
  await journey.field('expenses:files.choose').setInputFiles({ name: 'bill.png', mimeType: 'image/png', buffer: PICTURE });
  await page.getByRole('button', { name: journey.t('expenses:files.name', { number: 1 }) }).click();
  await expect(page.getByRole('img', { name: journey.t('expenses:files.name', { number: 1 }) })).toBeVisible();

  await journey.button('expenses:reverse').click();
  await journey.field('common:reason', dialog).fill('Paid by the landlord');
  await journey.button('expenses:reverse', dialog).click();
  await expect(journey.text('expenses:messages.reversed')).toBeVisible();
  expect(await reportOf(drawer)).toMatchObject({ expensePayouts: 125.5, expensePayoutReversals: 125.5, expectedCash: 500 });

  await journey.menu('expensesReport').click();
  await journey.field('reports:periodLabel').selectOption('Today');
  const lines = page.getByRole('table', { name: journey.t('reports:expensesReport.title') }).getByRole('row').filter({ hasText: `Bill ${number}` });
  await expect(lines).toHaveCount(2);
  await expect(lines.filter({ hasText: journey.t('expenses:statuses.Reversed') })).toContainText(figure('125.50'));
  const report = await ok<{ items: { entry: { description: string }; amount: number }[] }>(manager.token, 'GET', '/reports/expenses?preset=Today&pageSize=100');
  expect(report.items.filter((i) => i.entry.description === `Bill ${number}`).map((i) => i.amount)).toEqual([125.5, -125.5]);
});
