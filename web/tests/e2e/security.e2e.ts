import { createHmac } from 'node:crypto';
import type { Page } from '@playwright/test';
import { api, expect, lastName, ownerToken, test, unique } from './pharmacy.ts';

/** The authenticator application on the telephone: the code of now, or of a step of 30 seconds later. */
function authenticatorCode(secret: string, later = 0): string {
  const bits = [...secret.replace(/\s/g, '')].map((c) => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(c).toString(2).padStart(5, '0')).join('');
  const key = Buffer.from(bits.match(/.{8}/g)!.map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigInt64BE(BigInt(Math.floor(Date.now() / 30_000) + later));
  const hash = createHmac('sha1', key).update(counter).digest();
  return ((hash.readUInt32BE(hash[19] & 15) & 0x7fffffff) % 1_000_000).toString().padStart(6, '0');
}

/** Waits when the present step of 30 seconds is nearly over, so that a code is still good when it arrives. */
const freshStep = async (page: Page) => {
  const left = 30_000 - (Date.now() % 30_000);
  if (left < 8_000) await page.waitForTimeout(left + 200);
};

test('US-01-09 the owner copies a role, changes it and gives it to a user, and the change applies at once', async ({ journey, page }) => {
  const owner = await journey.user('OWNER');
  const user = await journey.user('CASHIER');
  await journey.signIn(owner.email);
  const names = { en: `Senior cashier ${lastName()}`, ar: `كاشير أول ${unique()}` };

  await journey.menu('roles').click();
  await journey.field('users:role').selectOption({ label: journey.language === 'ar' ? 'الكاشير' : 'Cashier' });
  await journey.button('users:rolesPage.clone').click();
  const copy = page.getByRole('dialog');
  await journey.field('users:rolesPage.nameAr', copy).fill(names.ar);
  await journey.field('users:rolesPage.nameEn', copy).fill(names.en);
  await journey.button('users:rolesPage.clone', copy).click();

  await expect(page.getByRole('heading', { name: journey.t('users:rolesPage.edit') })).toBeVisible();
  const [sell, viewUsers] = journey.language === 'ar' ? ['البيع من نقطة البيع', 'عرض المستخدمين'] : ['Sell at the POS', 'View users'];
  await expect(page.getByRole('checkbox', { name: sell, exact: true })).toBeChecked();
  await page.getByRole('checkbox', { name: viewUsers, exact: true }).check();
  await journey.field('users:rolesPage.discount').fill('12.5');
  await journey.button('common:save').click();
  await expect(journey.text('users:messages.saved')).toBeVisible();
  await expect(page.getByText('12.5%')).toBeVisible();

  await page.goto(`/settings/users/${user.id}`);
  await journey.button('users:changeRoles').click();
  const roles = page.getByRole('dialog');
  await roles.getByRole('checkbox', { name: names[journey.language], exact: true }).check();
  await roles.getByRole('checkbox', { name: journey.language === 'ar' ? 'الكاشير' : 'Cashier', exact: true }).uncheck();
  await journey.button('common:save', roles).click();
  await expect(journey.text('users:messages.saved')).toBeVisible();
  expect((await api<{ permissions: string[] }>(user.token, 'GET', '/auth/me')).permissions).toContain('identity.users.read'); // the open session of the user

  // A role in use stays.
  await journey.menu('roles').click();
  await journey.field('users:role').selectOption({ label: names[journey.language] });
  await journey.button('users:rolesPage.delete').click();
  await journey.button('users:rolesPage.delete', page.getByRole('dialog')).click();
  await expect(journey.text('errors:IDENTITY.ROLE_IN_USE')).toBeVisible();
});

test('US-01-18 and US-01-19 two-step sign-in: turn it on, use it, lose the telephone', async ({ journey, page }) => {
  test.setTimeout(150_000);
  const user = await journey.user('PHARMACIST');
  await journey.signIn(user.email);
  await page.goto('/settings/account');
  await journey.link('auth:mfa.turnOn').click();
  await journey.field('auth:currentPassword').fill('Nile-Pharma-2026');
  await journey.button('auth:mfa.next').click();
  await expect(page.getByRole('img', { name: journey.t('auth:mfa.qr') })).toBeVisible();
  await journey.text('auth:mfa.cannotScan').click();
  const secret = await page.getByRole('main').locator('code').innerText();
  expect(secret.replace(/\s/g, '')).toMatch(/^[A-Z2-7]{32}$/);

  await freshStep(page);
  await journey.field('auth:mfa.code').fill(authenticatorCode(secret));
  await journey.button('auth:mfa.turnOn').click();
  const recovery = page.getByRole('list', { name: journey.t('auth:mfa.recoveryTitle') }).getByRole('listitem');
  await expect(recovery).toHaveCount(10); // allInnerTexts does not wait for the answer of the server
  const codes = await recovery.allInnerTexts();
  expect(codes).toHaveLength(10);
  await journey.button('auth:mfa.kept').click();
  await expect(journey.text('auth:mfa.on')).toBeVisible();

  // The password alone opens nothing.
  await journey.button('navigation:signOut').click();
  await journey.submitSignIn(user.email, 'Nile-Pharma-2026');
  await expect(page.getByRole('heading', { name: journey.t('auth:mfa.signInTitle') })).toBeVisible();
  await page.goto('/settings/account');
  await expect(journey.button('auth:login.submit')).toBeVisible();

  await journey.submitSignIn(user.email, 'Nile-Pharma-2026');
  await freshStep(page);
  const code = authenticatorCode(secret, 1); // that of the enrollment was used
  await journey.field('auth:mfa.code').fill(code);
  await journey.button('auth:login.submit').click();
  await expect(journey.button('navigation:signOut')).toBeVisible();

  // The same code again, then a recovery code because the telephone is lost.
  await journey.button('navigation:signOut').click();
  await journey.submitSignIn(user.email, 'Nile-Pharma-2026');
  await journey.field('auth:mfa.code').fill(code);
  await journey.button('auth:login.submit').click();
  await expect(journey.text('errors:IDENTITY.MFA_CODE_INVALID')).toBeVisible();
  await journey.button('auth:mfa.useRecovery').click();
  await journey.field('auth:mfa.recoveryCode').fill(codes[0]);
  await journey.button('auth:login.submit').click();
  await expect(journey.button('navigation:signOut')).toBeVisible();
  await journey.button('navigation:signOut').click();

  const owner = await journey.user('OWNER');
  await journey.signIn(owner.email);
  await page.goto(`/settings/users/${user.id}`);
  await journey.button('users:confirm.mfaReset.action').click();
  await journey.button('users:confirm.mfaReset.action', page.getByRole('dialog')).click();
  await expect(journey.text('users:confirm.mfaReset.done')).toBeVisible();
  await journey.button('navigation:signOut').click();
  await journey.signIn(user.email); // with the password alone
});

test('US-10-03, US-10-05 and US-10-06 the owner reads what users did, saves the log as a file and checks that it is unchanged', async ({ journey, page }) => {
  test.setTimeout(240_000);
  const owner = await journey.user('OWNER');
  const cashier = await journey.user('CASHIER');
  await expect(api(cashier.token, 'POST', '/roles', {})).rejects.toThrow('403');
  await journey.signIn(owner.email);

  await journey.menu('audit').click();
  await journey.link('audit:activity.title').click();
  await expect(page.getByRole('heading', { level: 1, name: journey.t('audit:activity.title') })).toBeVisible(); // the page before it has a field of the same name
  await journey.field('audit:actor').selectOption({ label: cashier.fullName });
  await expect(page).toHaveURL(/[?&]userId=/); // the filter is in the address before the page is loaded again
  await expect(async () => {
    await page.reload(); // the log is written a moment later
    await expect(page.getByRole('row').filter({ hasText: 'POST /roles' })).toContainText('403', { timeout: 2_000 });
  }).toPass({ timeout: 20_000 });

  await journey.link('audit:title', page.getByRole('main')).click(); // the menu has one of this name too
  await journey.button('audit:export.title').click();
  await journey.button('audit:export.start', page.getByRole('dialog')).click();
  await journey.link('exports:open').click();
  const download = page.getByRole('button', { name: /audit-log-.*\.csv/ });
  await expect(download).toBeVisible({ timeout: 90_000 }); // the jobs run every 30 seconds
  const [file] = await Promise.all([page.waitForEvent('download'), download.click()]);
  expect(file.suggestedFilename()).toMatch(/^audit-log-.*\.csv$/);

  await journey.menu('audit').click();
  await journey.link('audit:chain.title').click();
  const start = journey.button('audit:chain.start');
  await expect(start).toBeEnabled({ timeout: 90_000 }); // the run in the other language may be checking
  await start.click();
  const own = page.getByRole('row').filter({ hasText: owner.fullName }); // another journey may start a newer one
  await expect(own).toContainText(journey.t('audit:chain.results.Passed'), { timeout: 90_000 });
  const { items } = await api<{ items: { result: string }[] }>(await ownerToken(), 'GET', '/audit/chain/verifications');
  expect(items.filter((v) => v.result === 'Failed')).toEqual([]);
});
