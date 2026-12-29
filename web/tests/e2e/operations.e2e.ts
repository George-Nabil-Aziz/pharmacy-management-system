import { expect, ok, test } from './counter.ts';
import { LIVE } from './pharmacy.ts';

// US-10-24-AC1, US-10-24-AC3, FR-10-052 to FR-10-054
test('E2E-51 the owner sees the state of the server and records a restore drill', { tag: LIVE }, async ({ journey, page }) => {
  const [owner, manager] = [await journey.user('OWNER'), await journey.user('MANAGER')];
  // The line for notifications (US-10-12) really opens in a browser: the policy of the page and the web server let it through.
  let answers = 0;
  page.on('websocket', (line) => line.on('framereceived', () => answers++));
  await journey.signIn(owner.email);
  await expect.poll(() => answers).toBeGreaterThan(0);
  await journey.menu('operations').click();
  const health = page.getByRole('region', { name: journey.t('operations:health.title') });
  await expect(health.getByText(journey.t('operations:health.names.database'))).toBeVisible();
  await expect(health.getByText(journey.t('operations:health.statuses.Unhealthy'), { exact: true })).toHaveCount(0);

  // No backup.ps1 runs beside the tests, and the page says so.
  await expect(page.getByRole('alert')).toContainText(journey.t('operations:backups.none'));
  await expect(page.getByText(journey.t('operations:backups.walOff'))).toBeVisible();
  await expect(page.getByRole('region', { name: journey.t('operations:jobs.title') }).getByRole('row').filter({ hasText: journey.t('operations:names.platform.audit-sealing') })).toBeVisible();

  const place = `Laptop ${journey.language}`;
  await journey.button('operations:drills.record').click();
  const dialog = page.getByRole('dialog');
  await journey.field('operations:drills.performedAt', dialog).fill('2026-12-20T10:00');
  await journey.field('operations:drills.backup', dialog).fill('2026-12-21T10:00');
  await journey.field('operations:drills.target', dialog).fill(place);
  await journey.field('operations:drills.minutes', dialog).fill('45');
  await journey.button('common:save', dialog).click();
  await expect(dialog.getByRole('alert')).toContainText(journey.t('errors:SETTINGS.DRILL_BACKUP_AFTER_DRILL'));
  await journey.field('operations:drills.backup', dialog).fill('2026-12-19T22:00');
  await journey.button('common:save', dialog).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('region', { name: journey.t('operations:drills.title') }).getByRole('row').filter({ hasText: place })).toContainText('45');
  const { items } = await ok<{ items: { targetEnvironment: string; result: string }[] }>(owner.token, 'GET', '!/platform/restore-drills');
  expect(items.find((d) => d.targetEnvironment === place)?.result).toBe('Passed');

  await journey.button('navigation:signOut').click();
  await journey.signIn(manager.email);
  await expect(journey.menu('users')).toBeVisible();
  await expect(journey.menu('operations')).toHaveCount(0);
});
