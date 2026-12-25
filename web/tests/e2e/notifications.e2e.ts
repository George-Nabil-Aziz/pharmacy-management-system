import pg from 'pg';
import { expect, medicine, ok, stock, test, type Medicine } from './counter.ts';
import { DATABASE, postgres } from './environment.ts';
import { ownerToken, type User } from './pharmacy.ts';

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
