import { PASSWORD } from './environment.ts';
import { api, branchId, expect, lastEmail, test, unique } from './pharmacy.ts';

test('E2E-01 sign in, go on after a pause, sign out, and a locked account', async ({ journey, page }) => {
  const cashier = await journey.user('CASHIER');
  await journey.signIn(cashier.email);
  await expect(page.locator('html')).toHaveAttribute('dir', journey.language === 'ar' ? 'rtl' : 'ltr');
  await expect(page.getByRole('banner').getByText(cashier.fullName)).toBeVisible();

  // After a pause the access token has expired: the server refuses it, and the page gets a new one without a sign-in.
  let refusals = 0;
  await page.route(/\/api\/v1\/catalog\/medicines(\?|$)/, async (route) => {
    const headers = route.request().headers();
    await route.continue(refusals++ === 0 ? { headers: { ...headers, authorization: 'Bearer expired' } } : {});
  });
  const refreshed = page.waitForResponse('**/api/v1/auth/refresh');
  const refused = page.waitForResponse((r) => /\/catalog\/medicines(\?|$)/.test(r.url()) && r.status() === 401);
  await journey.menu('medicines').click();
  await refused;
  expect((await refreshed).status()).toBe(200);
  await expect(page.getByRole('heading', { name: journey.t('catalog:title') })).toBeVisible();
  await expect.poll(() => refusals).toBeGreaterThan(1);

  await page.reload(); // the session also survives a new page
  await expect(page.getByRole('heading', { name: journey.t('catalog:title') })).toBeVisible();

  await journey.button('navigation:signOut').click();
  await expect(journey.button('auth:login.submit')).toBeVisible();
  await page.goto('/catalog/medicines');
  await expect(journey.button('auth:login.submit')).toBeVisible();

  for (let attempt = 1; attempt <= 4; attempt++) {
    const answer = page.waitForResponse('**/api/v1/auth/login');
    await journey.submitSignIn(cashier.email, `Wrong-password-${attempt}`);
    expect((await answer).status()).toBe(401);
    await expect(journey.text('errors:IDENTITY.INVALID_CREDENTIALS')).toBeVisible();
  }
  await journey.submitSignIn(cashier.email, 'Wrong-password-5');
  await expect(journey.text('errors:IDENTITY.ACCOUNT_LOCKED', { minutes: 15 })).toBeVisible();
  await journey.submitSignIn(cashier.email, PASSWORD);
  await expect(journey.text('errors:IDENTITY.ACCOUNT_LOCKED', { minutes: 15 })).toBeVisible();
});

test('E2E-02 the owner sets up the branch and invites a cashier, who signs in', async ({ journey, page }) => {
  const owner = await journey.user('OWNER');
  await journey.signIn(owner.email);

  await journey.menu('branchSettings').click();
  const days = journey.field('settings:names.NearExpiryThresholdDays');
  const wanted = Number(await days.inputValue()) === 60 ? 75 : 60; // both runs change the only branch
  await days.fill(String(wanted));
  await journey.button('common:save').click();
  await expect(journey.text('common:saved')).toBeVisible();
  // The entry of this owner, because the run in the other language may have changed the value again.
  const day = new Date();
  const [from, to] = [-1, 1].map((n) => new Date(day.getTime() + n * 86_400_000).toISOString().slice(0, 10));
  const { items: entries } = await api<{ items: { id: string }[] }>(owner.token, 'GET', `/audit/logs?from=${from}&to=${to}&eventCodes=SETTINGS.BRANCH_SETTING_CHANGED&actorUserId=${owner.id}&branchId=${await branchId()}`);
  expect(entries).toHaveLength(1);
  expect(JSON.stringify(await api(owner.token, 'GET', `/audit/logs/${entries[0].id}`))).toContain(String(wanted));

  const email = `cashier${unique()}@example.eg`;
  await journey.menu('users').click();
  await journey.link('users:new.title').click();
  await journey.field('users:fullName').fill('Mona Cashier');
  await journey.field('users:email').fill(email);
  await journey.field('users:preferredLanguage').selectOption(journey.language);
  await page.getByRole('checkbox', { name: journey.language === 'ar' ? 'الكاشير' : 'Cashier', exact: true }).check();
  await expect(page.getByRole('checkbox', { name: 'الفرع الرئيسي' })).toBeChecked(); // the only branch is already chosen
  await journey.button('users:new.submit.invitation').click();
  await expect(journey.text('users:messages.invited')).toBeVisible();
  await expect(page.getByText(journey.t('users:statuses.Invited'), { exact: true }).first()).toBeVisible();
  await journey.button('navigation:signOut').click();
  await expect(journey.button('auth:login.submit')).toBeVisible();

  const link = (await lastEmail(email)).match(/https?:\/\/\S+/)![0];
  expect(link).toContain('/accept-invitation?token=');
  await page.goto(link);
  await expect(page).not.toHaveURL(/token/);
  await journey.field('auth:newPassword').fill('Delta-Clinic-77');
  await journey.field('auth:confirmPassword').fill('Delta-Clinic-77');
  await journey.button('auth:savePassword').click();
  await expect(journey.text('auth:invitation.done')).toBeVisible();
  await journey.link('auth:login.title').click();
  await journey.submitSignIn(email, 'Delta-Clinic-77');
  await expect(page.getByRole('banner').getByText('Mona Cashier')).toBeVisible();
  await expect(page.getByRole('banner').getByText('الفرع الرئيسي')).toBeVisible();
  // The language of the invitation is that of the e-mails; the pages start in the language of the pharmacy (FR-10-043).
  if (journey.language === 'en') await page.getByRole('button', { name: 'English' }).click();
  await expect(journey.menu('pos')).toBeVisible();
  await expect(journey.menu('users')).toHaveCount(0);
});
