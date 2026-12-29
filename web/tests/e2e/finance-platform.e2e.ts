import pg from 'pg';
import { expect, line, medicine, ok, openDrawer, reportOf, sell, send, test } from './counter.ts';
import { DATABASE, OWNER, PASSWORD, postgres } from './environment.ts';
import { branchId, ownerToken, unique } from './pharmacy.ts';

/** Far above every amount of the other journeys, which record expenses at the same time. */
const LIMIT = 900_000;

async function setThreshold(value: string | null): Promise<void> {
  const token = await ownerToken();
  await expect(async () => {
    const { etag } = await send(token, 'GET', '!/settings/organization');
    expect((await send(token, 'PATCH', '!/settings/organization', { values: { ExpenseApprovalThreshold: value } }, etag)).status).toBe(200); // another journey may save a setting too
  }).toPass();
}

// US-09-16-AC1, AC2, FR-09-036
test('E2E-70 a large expense waits: the drawer pays and the report counts it only after another person approved it', async ({ journey, page }) => {
  const [manager, accountant] = [await journey.user('MANAGER'), await journey.user('ACCOUNTANT')];
  const number = unique();
  const dialog = page.getByRole('dialog');
  await ok(await ownerToken(), 'POST', '!/expense-categories', { nameAr: `أجهزة ${number}`, nameEn: `Equipment ${number}` });
  const drawer = await openDrawer(manager, LIMIT + 50_000);
  await setThreshold(`${LIMIT}.00`);
  try {
    await journey.signIn(manager.email);
    await journey.menu('expenses').click();
    await journey.link('expenses:new').click();
    await expect(page.getByRole('heading', { level: 1, name: journey.t('expenses:new') })).toBeVisible();
    await journey.field('expenses:category').selectOption(journey.language === 'ar' ? `أجهزة ${number}` : `Equipment ${number}`);
    await page.getByLabel(journey.t('expenses:amountInput', { currency: 'EGP' })).fill(String(LIMIT));
    await journey.field('expenses:source').selectOption('CashDrawer');
    await journey.field('expenses:description').fill(`Air conditioner ${number}`);
    await journey.button('expenses:record').click();
    await expect(journey.text('expenses:waitingOwn')).toBeVisible();
    await expect(journey.button('expenses:approve')).toHaveCount(0);
    expect(await reportOf(drawer)).toMatchObject({ expensePayouts: 0, expectedCash: LIMIT + 50_000 });
    await journey.button('navigation:signOut').click();

    // The accountant is told, opens the expense from the notification and approves it.
    await journey.signIn(accountant.email);
    await page.goto('/notifications?type=EXPENSE_PENDING_APPROVAL');
    await page.getByRole('listitem').filter({ hasText: manager.fullName }).getByRole('link', { name: journey.t('notifications:expensePendingApproval.title') }).click();
    await expect(page.getByRole('heading', { level: 1, name: `Air conditioner ${number}` })).toBeVisible();
    await journey.button('expenses:approve').click();
    await journey.button('expenses:approve', dialog).click();
    await expect(journey.text('expenses:messages.approved')).toBeVisible();
    expect(await reportOf(drawer)).toMatchObject({ expensePayouts: LIMIT, expectedCash: 50_000 });
    const report = await ok<{ items: { entry: { description: string }; amount: number }[] }>(accountant.token, 'GET', '/reports/expenses?preset=Today&pageSize=100');
    expect(report.items.filter((i) => i.entry.description.endsWith(number)).map((i) => i.amount)).toEqual([LIMIT]);
  } finally {
    await setThreshold(null);
  }
});

// US-10-07-AC1, US-10-11-AC1, US-10-15-AC1, US-09-22-AC1
test('E2E-71 the owner finds suspicious voids, chooses a daily digest, and sees which medicines bring the sales', async ({ journey, page }) => {
  test.setTimeout(150_000); // the job runs every 30 seconds
  const cashier = await journey.user('CASHIER');
  const m = await medicine({ packPrice: 100, batches: [{ number: 'A1', expires: 20, units: 400, cost: 2 }] });
  await sell(cashier, await openDrawer(cashier), 200, [line(m, 2)]);
  const client = new pg.Client(postgres(DATABASE));
  await client.connect();
  try {
    // Four voids of yesterday. The night of yesterday is over, so it is made to be evaluated once more.
    await client.query(
      `INSERT INTO platform.audit_logs (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, after_json, correlation_id, occurred_at)
       SELECT gen_random_uuid(), u.organization_id, $2, u.id, 'SALES.SALE_VOIDED', 'Sale', gen_random_uuid(), jsonb_build_object('cashierId', u.id), 'e2e', ((now() AT TIME ZONE 'Africa/Cairo')::date - 1 + time '12:00') AT TIME ZONE 'Africa/Cairo'
       FROM identity.users u, generate_series(1, 4) WHERE u.id = $1`,
      [cashier.id, await branchId()],
    );
    await expect
      .poll(
        async () => {
          const { rows } = await client.query<{ found: string }>("SELECT count(*) AS found FROM platform.suspicious_activity_findings WHERE user_id = $1 AND rule = 'ExcessiveVoids'", [cashier.id]);
          if (rows[0].found === '1') return true;
          await client.query('DELETE FROM platform.suspicious_activity_findings');
          await client.query('DELETE FROM platform.suspicious_activity_runs');
          await client.query("DELETE FROM platform.job_runs WHERE name = 'platform.suspicious-activity'");
          return false;
        },
        { message: 'the job evaluates yesterday', timeout: 100_000, intervals: [5_000] },
      )
      .toBe(true);
  } finally {
    await client.end();
  }

  await journey.signIn(OWNER.email, PASSWORD);
  await journey.menu('suspicious').click();
  const finding = page.getByRole('row').filter({ hasText: cashier.fullName }).filter({ hasText: journey.t('audit:suspicious.rules.ExcessiveVoids') });
  await expect(async () => {
    await page.reload(); // the same journey in the other language may have the date evaluated again at this moment
    await expect(finding).toBeVisible({ timeout: 3_000 });
  }).toPass({ timeout: 60_000 });
  await expect(finding).toContainText(journey.t('audit:suspicious.aboveLimit', { count: 4, limit: 3 }));
  await finding.getByRole('button').click();
  await page.getByRole('dialog').getByRole('listitem').first().getByRole('button').click();
  await expect(page.getByRole('dialog').getByText(journey.t('auditEvents:SALES.SALE_VOIDED'))).toBeVisible();
  await journey.button('common:close', page.getByRole('dialog')).click();
  await journey.button('common:close', page.getByRole('dialog')).click();

  const type = journey.t('notifications:figuresDriftDetected.title');
  await journey.menu('notificationRules').click();
  await page.getByRole('button', { name: journey.t('notifications:rules.editOf', { title: type }), exact: true }).click();
  await journey.field('notifications:rules.when', page.getByRole('dialog')).selectOption('DailyDigest');
  await journey.button('common:save', page.getByRole('dialog')).click();
  await expect(page.getByRole('main').getByRole('listitem').filter({ hasText: type })).toContainText(journey.t('notifications:rules.modes.DailyDigest'));

  await journey.menu('abcAnalysis').click();
  await journey.field('reports:periodLabel').selectOption('Today');
  await expect(page.getByRole('table', { name: journey.t('reports:abc.title') })).toBeVisible();
  const [today, name] = ['preset=Today&pageSize=100', m.name];
  const abc = await ok<{ items: { medicine: { nameEn: string }; netSales: number }[]; totals: { netSales: number } }>(await ownerToken(), 'GET', `/reports/analytics/abc?${today}`);
  expect(abc.items.find((i) => i.medicine.nameEn === name)?.netSales).toBeGreaterThan(0);
  await journey.menu('salesTrend').click();
  await expect(page.getByRole('heading', { level: 1, name: journey.t('reports:trend.title') })).toBeVisible();
  await expect(page.getByRole('table', { name: journey.t('reports:trend.title') })).toBeVisible();
  await journey.menu('expiryForecast').click();
  await expect(journey.text('reports:forecast.estimate')).toBeVisible();
  const forecast = await ok<{ items: { medicine: { nameEn: string }; unsoldUnits: number }[] }>(await ownerToken(), 'GET', '/reports/analytics/expiry-forecast?pageSize=100&sort=-unsoldUnits');
  expect(forecast.items.find((i) => i.medicine.nameEn === name)?.unsoldUnits).toBe(380); // what was sold today is no measure yet
  await journey.menu('slowMoving').click();
  await expect(page.getByRole('table', { name: journey.t('reports:slow.title') })).not.toContainText(name);
});
