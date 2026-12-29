import type { WebSocketRoute } from '@playwright/test';
import pg from 'pg';
import { expect, medicine, ok, stock, test, type Medicine } from './counter.ts';
import { DATABASE, postgres } from './environment.ts';
import { LIVE, ownerToken, type User } from './pharmacy.ts';

interface Notification {
  id: string;
  type: string;
  parameters: Record<string, unknown>;
  entity: { type: string; id: string } | null;
  status: string;
}

const notificationsOf = async (user: User, type: string) => (await ok<{ items: Notification[] }>(user.token, 'GET', `!/notifications?type=${type}`)).items;

/**
 * The expiry of batches is looked at every half hour and told once a day, from 06:00 in the time of the branch. A run of the tests
 * cannot wait for the next morning, so the records "already looked" and "already told today" are taken away until this batch is told.
 */
async function tellExpiry(m: Medicine): Promise<void> {
  const client = new pg.Client(postgres(DATABASE));
  await client.connect();
  try {
    await expect
      .poll(
        async () => {
          const { rows } = await client.query<{ told: boolean }>('SELECT near_expiry_reported_on IS NOT NULL AS told FROM inventory.batches WHERE medicine_id = $1', [m.id]);
          if (rows[0].told) return true;
          await client.query("DELETE FROM inventory.expiry_notices WHERE type = 'NEAR_EXPIRY'");
          await client.query("DELETE FROM platform.job_runs WHERE name = 'inventory.expiry'");
          return false;
        },
        { message: 'the job looks at the batch', timeout: 100_000, intervals: [3_000] },
      )
      .toBe(true);
  } finally {
    await client.end();
  }
}

// US-10-09-AC1, US-10-13-AC1, FR-10-025, FR-10-026, FR-10-032
test('E2E-16 low stock and medicines near their expiry are told to the manager', async ({ journey, page }) => {
  const hour = Number(new Intl.DateTimeFormat('en-GB', { hour: '2-digit', hourCycle: 'h23', timeZone: 'Africa/Cairo' }).format(new Date()));
  test.skip(hour < 6, 'expiry is told from 06:00 in the time of the branch');
  test.setTimeout(180_000); // the jobs run every 30 seconds
  const manager = await journey.user('MANAGER');
  const [low, near] = [await medicine({ batches: [{ number: 'L1', expires: 400, units: 4 }] }), await medicine({ batches: [{ number: 'N1', expires: 20, units: 30, cost: 2 }] })];
  await ok(await ownerToken(), 'PUT', `/inventory/reorder-settings/${low.id}`, { minQuantity: 20, maxQuantity: 60 });
  await tellExpiry(near);
  await expect.poll(async () => (await notificationsOf(manager, 'LOW_STOCK')).filter((n) => n.entity?.id === low.id).length, { timeout: 90_000 }).toBe(1);

  await journey.signIn(manager.email);
  await page.getByRole('banner').getByRole('button', { name: journey.t('notifications:title') }).click(); // the bell; its name goes on with the number of unread ones
  await page.getByRole('banner').getByRole('link', { name: journey.t('notifications:showAll') }).click();
  await expect(page.getByRole('heading', { name: journey.t('notifications:title') })).toBeVisible();

  await journey.field('notifications:type').selectOption('NEAR_EXPIRY');
  await expect(page.getByRole('main').getByText(journey.t('notifications:nearExpiry.title')).nth(1)).toBeVisible(); // the first one is the choice in the filter
  await journey.field('notifications:type').selectOption('LOW_STOCK');
  const notice = page.getByRole('main').getByRole('listitem').filter({ hasText: low.name }); // the pharmacy shows the English name first
  await expect(notice).toHaveCount(1);
  await expect(notice).toContainText('4');
  await expect(notice).toContainText('20');
  await expect(notice.getByText(journey.t('notifications:statuses.Unread'), { exact: true })).toBeVisible();

  // Opening the medicine marks it as read; dismissing takes it out of the list.
  await notice.getByRole('link', { name: journey.t('notifications:lowStock.title') }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(low.name);
  await expect.poll(async () => (await notificationsOf(manager, 'LOW_STOCK')).find((n) => n.entity?.id === low.id)!.status).toBe('Read');
  await page.goBack();
  await notice.getByRole('button', { name: journey.t('notifications:dismissOf', { title: journey.t('notifications:lowStock.title') }) }).click();
  await expect(notice).toHaveCount(0);
  expect(await stock(low)).toEqual({ L1: 4 }); // telling changes nothing
});

// US-10-10-AC1, US-10-11-AC1, US-10-12-AC1, FR-10-027 to FR-10-031
test('E2E-50 a document that waits is told at once, also after a break of the connection, and the owner decides who receives what', { tag: LIVE }, async ({ journey, page }) => {
  test.setTimeout(120_000);
  const [keeper, manager, owner] = [await journey.user('INVENTORY'), await journey.user('MANAGER'), await journey.user('OWNER')];
  const m = await medicine({ batches: [{ number: 'W1', expires: 400, units: 40, cost: 500 }] });
  const { items } = await ok<{ items: { id: string }[] }>(keeper.token, 'GET', `/inventory/batches?medicineId=${m.id}`);
  /** Worth more than one person may post alone. */
  const submit = async () => {
    const { id } = await ok<{ id: string }>(keeper.token, 'POST', '/inventory/adjustments', { lines: [{ batchId: items[0].id, direction: 'Decrease', quantity: 5, reasonCode: 'TheftOrLoss' }] });
    return ok<{ id: string; number: string; status: string }>(keeper.token, 'POST', `/inventory/adjustments/${id}/submit`);
  };

  // The real line of the browser, but the journey can cut it.
  let isCut = false;
  const lines: WebSocketRoute[] = [];
  await page.routeWebSocket(/\/hubs\/notifications/, (line) => {
    if (isCut) return void line.close();
    lines.push(line);
    line.connectToServer();
  });
  const log: string[] = [];
  page.on('console', (message) => log.push(message.text()));
  await journey.signIn(manager.email);
  await expect.poll(() => lines.length).toBeGreaterThan(0);
  await page.waitForTimeout(1_000); // the greeting of both sides

  const first = await submit();
  expect(first.status).toBe('PendingApproval');
  const banner = page.getByRole('banner');
  const title = journey.t('notifications:adjustmentPendingApproval.title');
  await expect(banner.getByRole('status')).toContainText(title, { timeout: 8_000 }); // the page alone would ask after a minute
  await banner.getByRole('button', { name: journey.t('notifications:title') }).click();
  const panel = banner.getByRole('region', { name: journey.t('notifications:title') });
  const notice = panel.getByRole('listitem').filter({ hasText: first.number });
  await expect(notice).toBeVisible();

  isCut = true;
  const before = lines.length;
  await lines.at(-1)!.close();
  const second = await submit();
  await page.waitForTimeout(3_000);
  await expect(panel.getByRole('listitem').filter({ hasText: second.number })).toHaveCount(0);
  isCut = false;
  await expect(panel.getByRole('listitem').filter({ hasText: second.number })).toBeVisible({ timeout: 45_000 }); // tries again after 0, 2, 10 and 30 seconds
  expect(lines.length).toBeGreaterThan(before);
  expect(log.join('\n')).not.toContain('access_token');

  // It leads to the document, where the manager decides.
  await notice.getByRole('link', { name: title }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(first.number);
  expect((await notificationsOf(keeper, 'ADJUSTMENT_PENDING_APPROVAL')).filter((n) => [first.id, second.id].includes(n.entity!.id))).toHaveLength(0);

  // The owner names a person for one kind. Each language changes another kind, because both run at the same time.
  const [type, key] = journey.language === 'ar' ? ['PAYABLES_DRIFT_DETECTED', 'payablesDriftDetected'] : ['CASH_SESSION_STILL_OPEN', 'cashSessionStillOpen'];
  await journey.button('navigation:signOut').click();
  await journey.signIn(owner.email);
  await journey.menu('notificationRules').click();
  const name = journey.t(`notifications:${key}.title`);
  await page.getByRole('button', { name: journey.t('notifications:rules.editOf', { title: name }) }).click();
  const dialog = page.getByRole('dialog', { name });
  await dialog.getByRole('checkbox', { name: journey.language === 'ar' ? 'المدير' : 'Manager', exact: true }).uncheck();
  await journey.button('common:save', dialog).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('main').getByRole('listitem').filter({ hasText: name }).getByText(journey.t('notifications:rules.changed'))).toBeVisible();
  const { items: rules } = await ok<{ items: { type: string; recipientRoles: string[]; source: string }[] }>(manager.token, 'GET', '/notification-rules');
  const rule = rules.find((r) => r.type === type)!;
  expect(rule.source).toBe('Organization');
  expect(rule.recipientRoles).not.toContain('MANAGER');
  expect(rule.recipientRoles).toContain('OWNER');
});
