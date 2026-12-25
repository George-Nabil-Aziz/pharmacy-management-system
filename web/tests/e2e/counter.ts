import type { BrowserContext, Locator, Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import pg from 'pg';
import { DATABASE, postgres, WEB_URL } from './environment.ts';
import { branchId, expect, Journey, openJourney, ownerToken, test as base, unique, uniqueWord, type Language, type User } from './pharmacy.ts';

// What the journeys at the counter share: data prepared and checked through the API, and the point of sale as a cashier uses it.

/** ------ The API ------ */

export interface Answer<T> {
  status: number;
  /** Error code of a refusal. */
  code?: string;
  etag: string | null;
  body: T;
}

interface Problem {
  code?: string;
  errors?: Record<string, string[]>;
}

/** Sends a request of this branch (`/sales`) or of the organization (`!/patients`) and returns also a refusal. */
export async function send<T = Record<string, unknown>>(token: string, method: string, url: string, body?: unknown, etag?: string | null): Promise<Answer<T>> {
  const path = url.startsWith('!') ? url.slice(1) : `/branches/${await branchId()}${url}`;
  const isForm = body instanceof FormData;
  const response = await fetch(`${WEB_URL}/api/v1${path}`, {
    method,
    headers: {
      Authorization: `Bearer ${token}`,
      ...(body !== undefined && !isForm && { 'Content-Type': 'application/json' }),
      ...(method !== 'GET' && { 'Idempotency-Key': randomUUID() }),
      ...(etag && { 'If-Match': etag }),
    },
    body: isForm ? body : body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  const json = (text ? JSON.parse(text) : undefined) as T;
  return { status: response.status, code: response.ok ? undefined : (json as Problem).code, etag: response.headers.get('ETag'), body: json };
}

/** The same for a request that has to succeed. */
export async function ok<T = Record<string, unknown>>(token: string, method: string, url: string, body?: unknown, etag?: string | null): Promise<T> {
  const answer = await send<T>(token, method, url, body, etag);
  if (answer.status >= 300) throw new Error(`${method} ${url}: ${answer.status} ${JSON.stringify(answer.body)}`);
  return answer.body;
}

const asOwner = async <T>(url: string) => ok<T>(await ownerToken(), 'GET', url);

/** ------ Medicines and stock ------ */

interface BatchInput {
  number: string;
  /** Days from today; negative for expired stock. */
  expires: number;
  units: number;
  /** Of one unit. */
  cost?: number;
}

interface MedicineInput {
  name?: string;
  packSize?: number;
  packPrice?: number;
  split?: boolean;
  taxRate?: number;
  prescriptionClass?: 'OTC' | 'PrescriptionOnly' | 'Controlled';
  ingredientId?: string;
  categoryId?: string;
  batches?: BatchInput[];
}

export interface Medicine {
  id: string;
  name: string;
  arabicName: string;
  barcode: string;
}

/** A barcode with a correct check digit. */
function gtin(): string {
  const digits = `622${unique()}`;
  const sum = [...digits].reduce((total, digit, i) => total + Number(digit) * (i % 2 === 0 ? 1 : 3), 0);
  return `${digits}${(10 - (sum % 10)) % 10}`;
}

const day = (offset: number) => new Date(Date.now() + offset * 86_400_000).toISOString().slice(0, 10);

const create = async (path: string, body: unknown) => (await ok<{ id: string }>(await ownerToken(), 'POST', path, body)).id;
export const category = (name = `Tablets ${unique()}`) => create('!/catalog/categories', { nameEn: name });
export const ingredient = (name: string) => create('!/catalog/active-ingredients', { nameEn: name, nameAr: `مادة ${name}` });

/** A medicine that no other journey uses, without tax unless a rate is given, with the stock that was there from the beginning. */
export async function medicine(input: MedicineInput = {}): Promise<Medicine> {
  const { packSize = 10, packPrice = 50, split = true, taxRate = 0, prescriptionClass = 'OTC' } = input;
  const number = unique();
  const [name, arabicName, barcode] = [`${input.name ?? 'Panadol'} ${number}`, `دواء ${number}`, gtin()];
  const { items: forms } = await asOwner<{ items: { id: string; code: string }[] }>('!/catalog/dosage-forms');
  const id = await create('!/catalog/medicines', {
    tradeNameEn: name,
    tradeNameAr: arabicName,
    categoryId: input.categoryId ?? (await category()),
    dosageFormId: forms.find((f) => f.code === 'TABLET')!.id,
    taxCategoryId: await create('!/catalog/tax-categories', { code: `T${number}`, nameEn: `Tax ${taxRate}%`, ratePercent: taxRate }),
    packSize,
    baseUnitNameEn: 'tablet',
    baseUnitNameAr: 'قرص',
    allowSplitPack: split,
    prescriptionClass,
    price: { packPrice },
    barcodes: [{ code: barcode, format: 'Gtin' }],
    ingredients: input.ingredientId ? [{ activeIngredientId: input.ingredientId, strengthValue: 500, strengthUnit: 'mg', sortOrder: 1 }] : [],
  });
  const lines = (input.batches ?? []).map((b) => ({ medicineId: id, batchNumber: b.number, expiry: day(b.expires), unitCost: b.cost ?? 2, units: b.units }));
  if (lines.length > 0) {
    const document = await create('/inventory/opening-balances', { note: 'First count', lines });
    await ok(await ownerToken(), 'POST', `/inventory/opening-balances/${document}/post`);
  }
  return { id, name, arabicName, barcode };
}

/** Units on hand of each batch. */
export async function stock({ id }: Medicine): Promise<Record<string, number>> {
  const { items } = await asOwner<{ items: { batchNumber: string; onHand: number }[] }>(`/inventory/batches?medicineId=${id}`);
  return Object.fromEntries(items.map((b) => [b.batchNumber, b.onHand]));
}

export interface Movement {
  type: string;
  batchNumber: string;
  quantityDelta: number;
  unitCost: number;
  sourceDocumentId: string;
}

/** The stock card without the first count. */
export async function movements({ id }: Medicine): Promise<Movement[]> {
  const { items } = await asOwner<{ items: Movement[] }>(`/inventory/medicines/${id}/stock-card?limit=200`);
  return items.filter((m) => m.type !== 'OpeningBalance');
}

/** ------ Money and sales ------ */

export interface Sale {
  id: string;
  invoiceNumber: string;
  status: string;
  totalAmount: number;
  netAmount: number;
  taxAmount: number;
  patient: { id: string } | null;
  void: { voidedAt: string; reason: string } | null;
  lines: { id: string; medicineId: string; unit: string; quantity: number; totalAmount: number; batches: { id: string; batchNumber: string; quantityBaseUnits: number; unitCost: number }[] }[];
  payments: { method: string; amount: number; tenderedAmount: number | null; changeAmount: number | null; terminalReference: string | null; cardLast4: string | null }[];
  prints: { copyNumber: number; format: string; language: string }[];
}

export interface CashReport {
  type: 'X' | 'Z';
  openingFloat: number;
  cashSales: number;
  cashVoids: number;
  cashRefunds: number;
  expectedCash: number;
  sales: { saleCount: number; voidCount: number; returnCount: number };
  session: { status: string; closing: { countedCash: number; variance: number; varianceNote: string | null } | null };
}

export const line = (m: Medicine, quantity: number, unit: 'Pack' | 'BaseUnit' = 'Pack', more: object = {}) => ({ medicineId: m.id, quantity, unit, ...more });
export const cash = (tenderedAmount: number) => ({ method: 'Cash', tenderedAmount });
export const card = (amount: number) => ({ method: 'Card', amount, terminalReference: 'A1B2C3D4' });

export const openDrawer = async (user: User, openingFloat = 500) => (await ok<{ id: string }>(user.token, 'POST', '/cash-sessions', { openingFloat })).id;

/** The drawer that the user opened on the screen. */
export const drawerOf = async (user: User) => (await ok<{ id: string }>(user.token, 'GET', '/cash-sessions/current')).id;

const saleBody = (cashSessionId: string, expectedTotal: number, lines: object[], payments: object[], more: object) => ({ cashSessionId, lines, payments, expectedTotal, ...more });

/** A sale that was made before the journey starts. */
export const sell = (user: User, drawer: string, total: number, lines: object[], payments: object[] = [cash(total)], more: object = {}) =>
  ok<Sale>(user.token, 'POST', '/sales', saleBody(drawer, total, lines, payments, more));

/** A sale that the server has to refuse, whatever the screen allows. */
export const trySale = (user: User, drawer: string, total: number, lines: object[], payments: object[] = [cash(total)], more: object = {}) =>
  send<Problem & { shortages?: { sellable: number }[] }>(user.token, 'POST', '/sales', saleBody(drawer, total, lines, payments, more));

/** A sale with its costs. */
export const saleById = (id: string) => asOwner<Sale>(`/sales/${id}`);

export async function salesOf({ id }: Medicine): Promise<{ id: string; invoiceNumber: string; status: string }[]> {
  return (await asOwner<{ items: { id: string; invoiceNumber: string; status: string }[] }>(`/sales?medicineId=${id}`)).items;
}

/** The report of a drawer, open or closed. */
export const reportOf = (drawer: string) => asOwner<CashReport>(`/cash-sessions/${drawer}/report`);

/** The audit entries about a record. */
export const auditEntries = async (entityId: string) => (await asOwner<{ items: { id: string; eventCode: string; actorUserId: string }[] }>(`!/audit/logs?entityId=${entityId}&from=${day(-1)}&to=${day(1)}`)).items;
export const auditOf = async (entityId: string) => (await auditEntries(entityId)).map((e) => e.eventCode);

/** Everything a sale would change. */
export const traces = async (drawer: string, ...medicines: Medicine[]) => ({
  stock: await Promise.all(medicines.map(stock)),
  movements: (await Promise.all(medicines.map(movements))).flat().length,
  sales: (await Promise.all(medicines.map(salesOf))).flat().length,
  cash: (await reportOf(drawer)).expectedCash,
  payments: (await reportOf(drawer)).sales.saleCount,
});

/** ------ Patients and prescriptions ------ */

export interface Patient {
  id: string;
  name: string;
}

/** Medical data needs the consent of the patient. */
export async function patient(pharmacist: User, allergyTo?: string): Promise<Patient> {
  const name = `Mona ${uniqueWord()}`;
  const { id } = await ok<{ id: string }>(pharmacist.token, 'POST', '!/patients', { fullName: name, mobilePhone: `010${unique().slice(1)}` });
  if (allergyTo) {
    await ok(pharmacist.token, 'POST', `!/patients/${id}/consents`, { purpose: 'MedicalDataStorage', status: 'Granted', method: 'Verbal' });
    await ok(pharmacist.token, 'POST', `!/patients/${id}/allergies`, { activeIngredientId: allergyTo, severity: 'Severe', source: 'PatientReported', reaction: 'Rash' });
  }
  return { id, name };
}

/** The smallest picture there is. */
export const PICTURE = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');

export interface Prescription {
  id: string;
  number: string;
  status: string;
  expiresOn: string;
  prescriptionDate: string;
  prescriberId: string;
  prescriberNameSnapshot: string;
  items: { id: string; medicineId: string; dispensedQuantityBaseUnits: number; remainingQuantityBaseUnits: number }[];
  dispensingRecords: { batchNumber: string; quantityBaseUnits: number; pharmacistUserId: string; saleNumber: string; reversesDispensingRecordId: string | null }[];
  history: { fromStatus: string | null; toStatus: string }[];
}

export const prescriptionById = (id: string) => asOwner<Prescription>(`/prescriptions/${id}`);

interface RegisterEntry {
  entryType: string;
  quantityBaseUnits: number;
  balanceAfterBaseUnits: number;
  reversesEntryId: string | null;
}

/** What the register of controlled medicines has about one of them. */
export const registerOf = async ({ id }: Medicine) => (await asOwner<{ items: RegisterEntry[] }>(`/controlled-register?medicineId=${id}&from=${day(-1)}&to=${day(1)}`)).items;

/** A prescription with one item that a pharmacist has already verified. */
export async function verifiedPrescription(pharmacist: User, patientId: string, m: Medicine, units: number): Promise<Prescription> {
  const { token } = pharmacist;
  const { id } = await ok<Prescription>(token, 'POST', '/prescriptions', {
    patientId,
    prescriber: { fullName: `Dr. Samir ${uniqueWord()}`, licenseNumber: '12345' },
    prescriptionDate: day(0),
    items: [{ medicineId: m.id, prescribedQuantity: units, prescribedUnit: 'BaseUnit' }],
  });
  const picture = new FormData();
  picture.append('file', new Blob([PICTURE], { type: 'image/png' }), 'prescription.png');
  await ok(token, 'POST', `/prescriptions/${id}/attachments`, picture);
  const draft = await send<Prescription>(token, 'GET', `/prescriptions/${id}`);
  await ok(token, 'POST', `/prescriptions/${id}/submit`, {}, draft.etag);
  const waiting = await send<Prescription>(token, 'GET', `/prescriptions/${id}`);
  return ok<Prescription>(
    token,
    'POST',
    `/prescriptions/${id}/verify`,
    {
      checklistVersion: 1,
      checklist: { prescriberAndDateLegible: true, patientIdentityMatches: true, attachmentMatchesItems: true },
      itemAcknowledgements: waiting.body.items.map((i) => ({ itemId: i.id, verified: true })),
    },
    waiting.etag,
  );
}

/** ------ The screen ------ */

/** A number as it stands in a text, not as a part of a longer one. */
export const figure = (text: string) => new RegExp(`(?<![\\d.,])${text.replaceAll('.', '\\.')}(?![\\d]|[.,]\\d)`);

/** What was printed: the element with the look it has on paper. */
export class Paper {
  readonly text: string;
  /** In millimetres. */
  readonly width: number;
  readonly direction: string;
  private readonly rows: { label: string; value: string }[];

  constructor(text: string, width: number, direction: string, rows: { label: string; value: string }[]) {
    this.text = text;
    this.width = width;
    this.direction = direction;
    this.rows = rows;
  }

  /** The value printed next to a label. */
  row(label: string): string {
    const found = this.rows.find((r) => r.label.startsWith(label));
    if (!found) throw new Error(`"${label}" is not printed: ${this.text}`);
    return found.value;
  }
}

/** The dialog of the printer cannot be tested, so the page counts instead what it would print. */
const COUNT_PRINTS = { content: 'window.prints = 0; window.print = () => { window.prints++; };' };

export class Counter {
  readonly journey: Journey;
  readonly page: Page;

  constructor(journey: Journey) {
    this.journey = journey;
    this.page = journey.page;
  }

  dialog = () => this.page.getByRole('dialog');
  search = () => this.page.getByRole('combobox', { name: this.journey.t('pos:search') });
  lines = (m: Medicine) => this.page.getByRole('group', { name: m.name });
  quantity = (row: Locator, m: Medicine) => row.getByLabel(this.journey.t('pos:quantityOf', { name: m.name }), { exact: true });
  unit = (row: Locator, m: Medicine) => row.getByLabel(this.journey.t('pos:unitOf', { name: m.name }), { exact: true });
  totals = () => this.page.getByRole('complementary', { name: this.journey.t('pos:totals') });
  payButton = () => this.journey.button('pos:pay');
  completeButton = () => this.journey.button('pos:payment.complete', this.dialog());
  /** What the last sale left on the screen. */
  completed = () => this.page.getByRole('region', { name: this.journey.t('pos:completed.title') });

  async open(): Promise<void> {
    await this.journey.menu('pos').click();
    await expect(this.search()).toBeEnabled();
  }

  /** A scanner types faster than any person, so the keys are sent without waiting for each other, and presses Enter. */
  async scan(m: Medicine): Promise<void> {
    const keyboard = await this.page.context().newCDPSession(this.page);
    const keys = [...[...m.barcode].map((key) => ({ key, code: `Digit${key}`, text: key, windowsVirtualKeyCode: key.charCodeAt(0) })), { key: 'Enter', code: 'Enter', text: '\r', windowsVirtualKeyCode: 13 }];
    await Promise.all(keys.flatMap(({ text, ...key }) => [keyboard.send('Input.dispatchKeyEvent', { type: 'keyDown', text, ...key }), keyboard.send('Input.dispatchKeyEvent', { type: 'keyUp', ...key })]));
    await keyboard.detach();
  }

  /** The choices of a field that searches. The header has a select, so its options are left out. */
  async find(field: Locator, text: string): Promise<Locator> {
    await field.fill(text);
    const choice = this.page.getByRole('listbox').getByRole('option').filter({ hasText: text });
    await expect(choice).toHaveCount(1);
    return choice;
  }

  async add(m: Medicine): Promise<void> {
    await (await this.find(this.search(), m.name)).click();
    await expect(this.lines(m)).not.toHaveCount(0);
  }

  async linkPatient(p: Patient): Promise<void> {
    await (await this.find(this.page.getByRole('combobox', { name: this.journey.t('pos:patient.find') }), p.name)).click();
    await expect(this.page.getByRole('region', { name: this.journey.t('pos:patient.title') }).getByText(p.name)).toBeVisible();
  }

  /** Opens the payment with its key and types what the customer gives. */
  async takeCash(tendered: string): Promise<void> {
    await expect(this.payButton()).toBeEnabled();
    await this.page.keyboard.press('F9');
    await this.journey.field('pos:payment.cash', this.dialog()).fill(tendered);
  }

  async completeSale(): Promise<Sale> {
    await this.completeButton().click();
    await expect(this.completed()).toBeVisible();
    return this.lastSale();
  }

  /** The sale whose number is on the screen, as the server has it. */
  async lastSale(): Promise<Sale> {
    const [number] = /\S+-INV-\d{4}-\d{6}/.exec(await this.completed().innerText())!;
    const { items } = await asOwner<{ items: { id: string }[] }>(`/sales?invoiceNumber=${number}`);
    expect(items).toHaveLength(1);
    return saleById(items[0].id);
  }

  /** The pharmacist or the manager signs in inside a dialog. */
  async approve(by: User, password: string): Promise<void> {
    await this.dialog().locator('input[type=email]').fill(by.email);
    await this.dialog().locator('input[type=password]').fill(password);
    await this.dialog().locator('button[type=submit]').click();
  }

  prints = () => this.page.evaluate<number>('window.prints');

  /** The paper of the print with this number since the page was loaded. */
  async printed(count = 1): Promise<Paper> {
    await expect.poll(this.prints, 'number of prints').toBe(count);
    await this.page.emulateMedia({ media: 'print' });
    const area = this.page.locator('.print-area');
    await expect(area).toBeVisible();
    const rows = await area.locator('dl > div').evaluateAll((all) => all.map((row) => ({ label: row.children[0].textContent ?? '', value: row.children[1].textContent ?? '' })));
    const paper = new Paper(await area.innerText(), ((await area.boundingBox())!.width * 25.4) / 96, (await area.getAttribute('dir')) ?? '', rows);
    await expect(this.page.getByRole('navigation')).toBeHidden();
    await this.page.emulateMedia({ media: 'screen' });
    await this.page.evaluate("void window.dispatchEvent(new Event('afterprint'))"); // the printer is done
    return paper;
  }
}

/** ------ The journeys ------ */

const TAKINGS = 1;

interface Fixtures {
  /** The point of sale on the page of the journey. */
  counter: Counter;
  /** Another person at another computer. */
  colleague: () => Promise<Counter>;
}

interface Options {
  /** Nobody else sells meanwhile. The daily sales have no filter, so a journey that compares them has to be alone in the branch. */
  alone: boolean;
  takings: void;
}

/** For every journey that sells: it gives way to a journey that has to be alone. */
export const test = base.extend<Fixtures & Options>({
  alone: [false, { option: true }],
  takings: [
    async ({ alone }, run) => {
      const client = new pg.Client(postgres(DATABASE));
      await client.connect();
      await client.query(`SELECT pg_advisory_lock${alone ? '' : '_shared'}(${TAKINGS})`);
      await run();
      await client.end();
    },
    { auto: true, timeout: 240_000 },
  ],
  counter: async ({ journey, page }, run) => {
    await page.addInitScript(COUNT_PRINTS);
    await run(new Counter(journey));
  },
  colleague: async ({ browser, baseURL, locale }, run, info) => {
    const others: { context: BrowserContext; errors: string[] }[] = [];
    await run(async () => {
      const context = await browser.newContext({ baseURL, locale });
      const page = await context.newPage();
      await page.addInitScript(COUNT_PRINTS);
      const { journey, errors } = await openJourney(page, info.project.name as Language);
      others.push({ context, errors });
      return new Counter(journey);
    });
    for (const { context } of others) await context.close();
    expect(others.flatMap((o) => o.errors), 'errors of the other pages').toEqual([]);
  },
});

export { expect };
