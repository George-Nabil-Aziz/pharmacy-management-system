import { test as base, expect, type Locator, type Page } from '@playwright/test';
import { randomInt } from 'node:crypto';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import pg from 'pg';
import { DATABASE, OWNER, PASSWORD, postgres, WEB_URL } from './environment.ts';

export type Language = 'ar' | 'en';
type Texts = { [key: string]: string | Texts };

export interface User {
  id: string;
  email: string;
  fullName: string;
  token: string;
}

/** Every journey seems to come from another computer, because sign-ins are limited per address. The API trusts this header from its own computer only. */
export const address = () => `10.${randomInt(1, 250)}.${randomInt(1, 250)}.${randomInt(1, 250)}`;

/** Something that no other journey uses. */
export const unique = () => randomInt(1e8, 1e9).toString();

/** A last name that no other journey uses; names of people have no digits. */
export const lastName = () => Array.from({ length: 8 }, () => String.fromCharCode(randomInt(97, 123))).join('').replace(/^./, (c) => c.toUpperCase());

/** Calls the API, to prepare a journey and to check what it did. */
export async function api<T = Record<string, never>>(token: string | null, method: string, url: string, body?: unknown, headers: Record<string, string> = {}): Promise<T> {
  const response = await fetch(`${WEB_URL}/api/v1${url}`, {
    method,
    headers: { 'Content-Type': 'application/json', 'X-Forwarded-For': address(), ...(token && { Authorization: `Bearer ${token}` }), ...headers },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`${method} ${url}: ${response.status} ${text}`);
  return (text ? JSON.parse(text) : undefined) as T;
}

export const signInByApi = async (email: string, password: string) => (await api<{ accessToken: string }>(null, 'POST', '/auth/login', { email, password })).accessToken;

let owner: Promise<string> | undefined;
export const ownerToken = () => (owner ??= signInByApi(OWNER.email, PASSWORD));

export async function branchId(): Promise<string> {
  return (await api<{ branches: { id: string }[] }>(await ownerToken(), 'GET', '/auth/me')).branches[0].id;
}

/** A barcode with a correct check digit. */
export function gtin(): string {
  const digits = `622${unique()}`;
  const sum = [...digits].reduce((total, digit, i) => total + Number(digit) * (i % 2 === 0 ? 1 : 3), 0);
  return `${digits}${(10 - (sum % 10)) % 10}`;
}

/** A barcode scanner is a keyboard: it types the code into the field with the focus and presses Enter. */
export async function scan(page: Page, code: string): Promise<void> {
  await page.keyboard.type(code);
  await page.keyboard.press('Enter');
}

export interface Medicine {
  id: string;
  name: string;
  barcode: string;
}

/** A medicine of its own category; `values` replace the defaults of the request (POST /catalog/medicines). */
export async function createMedicine(values: Record<string, unknown> = {}): Promise<Medicine> {
  const token = await ownerToken();
  const [name, barcode] = [`Medicine ${unique()}`, gtin()];
  const { id: categoryId } = await api<{ id: string }>(token, 'POST', '/catalog/categories', { nameEn: `Category ${unique()}` });
  const { items: forms } = await api<{ items: { id: string }[] }>(token, 'GET', '/catalog/dosage-forms');
  const request = { tradeNameEn: name, categoryId, dosageFormId: forms[0].id, packSize: 20, baseUnitNameEn: 'tablet', allowSplitPack: true, price: { packPrice: 100 }, barcodes: [{ code: barcode, format: 'Gtin' }], ...values };
  const { id } = await api<{ id: string }>(token, 'POST', '/catalog/medicines', request);
  return { id, name: request.tradeNameEn, barcode };
}

export async function createSupplier(): Promise<{ id: string; name: string }> {
  const name = `Supplier ${unique()}`;
  const { id } = await api<{ id: string }>(await ownerToken(), 'POST', '/suppliers', { nameEn: name });
  return { id, name };
}

/** The newest e-mail to this address. It waits in the database, because no mail server is configured. */
export async function lastEmail(recipient: string): Promise<string> {
  const client = new pg.Client(postgres(DATABASE));
  await client.connect();
  try {
    const { rows } = await client.query<{ body: string }>('SELECT body FROM platform.emails WHERE recipient = $1 ORDER BY id DESC LIMIT 1', [recipient]);
    return rows[0].body;
  } finally {
    await client.end();
  }
}

/** The journeys find everything by the texts of the application, in the language of the run. */
export class Journey {
  readonly page: Page;
  readonly language: Language;
  private readonly texts = new Map<string, Texts>();

  constructor(page: Page, language: Language) {
    this.page = page;
    this.language = language;
  }

  /** `users:new.title`, as in the application. */
  t(key: string, values: Record<string, string | number> = {}): string {
    const [file, name] = key.split(':');
    if (!this.texts.has(file)) this.texts.set(file, JSON.parse(readFileSync(path.resolve(import.meta.dirname, `../../src/locales/${this.language}/${file}.json`), 'utf8')) as Texts);
    const texts = this.texts.get(file)!;
    const text = texts[name] ?? name.split('.').reduce<string | Texts | undefined>((t, part) => (typeof t === 'object' ? t[part] : undefined), texts);
    if (typeof text !== 'string') throw new Error(`No text ${key}`);
    return text.replace(/\{\{(\w+)\}\}/g, (_, value: string) => String(values[value]));
  }

  button = (key: string, within: Page | Locator = this.page) => within.getByRole('button', { name: this.t(key), exact: true });
  link = (key: string, within: Page | Locator = this.page) => within.getByRole('link', { name: this.t(key), exact: true });
  field = (key: string, within: Page | Locator = this.page) => within.getByLabel(this.t(key), { exact: true });
  text = (key: string, values?: Record<string, string | number>) => this.page.getByText(this.t(key, values), { exact: true });
  menu = (key: string) => this.page.getByRole('navigation').getByRole('link', { name: this.t(`navigation:${key}`), exact: true });

  /** A user with one role in the only branch, who has already chosen a password. */
  async user(role: string, name?: string): Promise<User> {
    const token = await ownerToken();
    const roles = await api<{ id: string; systemCode: string }[]>(token, 'GET', '/roles');
    const email = `${role.toLowerCase()}${unique()}@example.eg`;
    const fullName = name ?? `Test ${role[0]}${role.slice(1).toLowerCase()} ${lastName()}`;
    const created = await api<{ id: string; temporaryPassword: string }>(token, 'POST', '/users', {
      email,
      fullName,
      phoneNumber: null,
      preferredLanguage: this.language,
      roleIds: [roles.find((r) => r.systemCode === role)!.id],
      allBranches: role === 'OWNER',
      branches: role === 'OWNER' ? [] : [{ branchId: await branchId(), isDefault: true }],
    });
    const own = await signInByApi(email, created.temporaryPassword);
    await api(own, 'POST', '/auth/password/change', { currentPassword: created.temporaryPassword, newPassword: PASSWORD });
    await api(own, 'PUT', '/me/preferences', { language: this.language, theme: 'Light' });
    return { id: created.id, email, fullName, token: own };
  }

  async signIn(email: string, password = PASSWORD): Promise<void> {
    await this.page.goto('/login');
    await this.submitSignIn(email, password);
    await expect(this.button('navigation:signOut')).toBeVisible();
  }

  async submitSignIn(email: string, password: string): Promise<void> {
    await this.field('auth:email').fill(email);
    await this.field('auth:password').fill(password);
    await this.button('auth:login.submit').click();
  }
}

/** The tag of a journey that needs the real line for notifications: `test('…', { tag: LIVE }, …)`. */
export const LIVE = '@live';

/**
 * Prepares a new page for a journey in this language. `errors` collects what must not happen on it. Without `isLive` nobody answers the
 * line for notifications, so the page asks every minute: the web server of the tests ends more often with Node 24.15 on Windows when
 * lines through it are cut (E2E-TEST-PLAN §5.1).
 */
export async function openJourney(page: Page, language: Language, isLive = false): Promise<{ journey: Journey; errors: string[] }> {
  await page.context().setExtraHTTPHeaders({ 'X-Forwarded-For': address() });
  await page.addInitScript((value) => {
    if (!localStorage.getItem('pms-preferences')) localStorage.setItem('pms-preferences', value);
  }, JSON.stringify({ state: { language, theme: 'light' }, version: 0 }));
  if (!isLive) await page.routeWebSocket(/\/hubs\//, () => undefined);
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => {
    if (message.text().includes('Content Security Policy')) errors.push(message.text());
  });
  return { journey: new Journey(page, language), errors };
}

/** Every journey runs once in Arabic and once in English (E2E-TEST-PLAN §1). */
export const test = base.extend<{ journey: Journey }>({
  journey: async ({ page }, run, info) => {
    const { journey, errors } = await openJourney(page, info.project.name as Language, info.tags.includes(LIVE));
    await run(journey);
    expect(errors, 'errors of the page').toEqual([]);
  },
});

export { expect };
