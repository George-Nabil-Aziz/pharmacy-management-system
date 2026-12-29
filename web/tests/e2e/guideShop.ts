import pg from 'pg';
import { card, cash, ok, openDrawer, sell, send, type Medicine } from './counter.ts';
import { DATABASE, postgres } from './environment.ts';
import { branchId, gtin, ownerToken, type Journey, type User } from './pharmacy.ts';

// The pharmacy in the pictures of docs/user-guide. Its people, medicines and numbers are invented.

const PEOPLE = {
  cashier: ['CASHIER', 'سارة محمود', 'sara'],
  secondCashier: ['CASHIER', 'أحمد فؤاد', 'ahmed'],
  pharmacist: ['PHARMACIST', 'د. منى عادل', 'mona'],
  storekeeper: ['INVENTORY', 'محمد إبراهيم', 'mohamed'],
  manager: ['MANAGER', 'كريم حسن', 'karim'],
  accountant: ['ACCOUNTANT', 'ليلى مصطفى', 'laila'],
  owner: ['OWNER', 'عمر فاروق', 'omar'],
} as const;

const hired = new Map<string, Promise<User>>();
/** Each person has one account, however many chapters it is in. */
export function person(journey: Journey, who: keyof typeof PEOPLE): Promise<User> {
  const [role, name, mailbox] = PEOPLE[who];
  if (!hired.has(who)) hired.set(who, journey.user(role, name, `${mailbox}@example.eg`));
  return hired.get(who)!;
}

/** Today in Cairo, or so many days later. */
export const day = (offset = 0) => new Date(Date.now() + offset * 86_400_000).toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' });

/** Sets what a page of the application changes only with the version it has read. */
export async function change<T = Record<string, unknown>>(token: string, method: string, url: string, body?: unknown, readFrom = url): Promise<T> {
  const { etag } = await send(token, 'GET', readFrom);
  return ok<T>(token, method, url, body, etag);
}

interface Goods {
  ar: string;
  en: string;
  price: number;
  packSize?: number;
  form?: string;
  unit?: string;
  prescriptionClass?: string;
  ingredients?: object[];
  stock?: { batch: string; expires: number; units: number; cost: number }[];
}

export interface Shop {
  painkiller: Medicine;
  vitamin: Medicine;
  antibiotic: Medicine;
  /** Out of stock; the painkiller is its alternative. */
  feverReducer: Medicine;
  syrup: Medicine;
  drops: Medicine;
  /** Its goods arrive in the chapter of the storekeeper. */
  supplier: string;
}

let opened: Promise<Shop> | undefined;
/** Made for the first chapter that asks, so that a chapter can also run alone (`-g`). */
export const shop = () => (opened ??= open());

async function open(): Promise<Shop> {
  const token = await ownerToken();
  const create = async (url: string, body: unknown) => (await ok<{ id: string }>(token, 'POST', url, body)).id;
  await change(token, 'PATCH', '!/settings/organization', { values: { MedicineNameDisplay: 'UiLanguagePrimary' } });
  const { userId } = await ok<{ userId: string }>(token, 'GET', '!/auth/me');
  await change(token, 'PATCH', `!/users/${userId}`, { fullName: 'هالة فاروق', phoneNumber: null, preferredLanguage: 'ar' });

  const categoryId = await create('!/catalog/categories', { nameEn: 'General', nameAr: 'أدوية عامة' });
  const manufacturerId = await create('!/catalog/manufacturers', { nameEn: 'Delta Demo Pharma', nameAr: 'شركة الدلتا التجريبية للأدوية' });
  const painRelief = { activeIngredientId: await create('!/catalog/active-ingredients', { nameEn: 'Demo analgesic', nameAr: 'مادة مسكّنة تجريبية' }), strengthValue: 500, strengthUnit: 'mg', sortOrder: 1 };
  const antibacterial = { activeIngredientId: await create('!/catalog/active-ingredients', { nameEn: 'Demo antibacterial', nameAr: 'مادة مضادة للبكتيريا تجريبية' }), strengthValue: 250, strengthUnit: 'mg', sortOrder: 1 };
  const { items: forms } = await ok<{ items: { id: string; code: string }[] }>(token, 'GET', '!/catalog/dosage-forms');
  const make = async ({ ar, en, price, packSize = 20, form = 'TABLET', unit = 'قرص', prescriptionClass = 'OTC', ingredients = [], stock = [] }: Goods): Promise<Medicine> => {
    const barcode = gtin();
    const id = await create('!/catalog/medicines', {
      tradeNameAr: ar, tradeNameEn: en, categoryId, manufacturerId, dosageFormId: forms.find((f) => f.code === form)!.id, packSize, baseUnitNameEn: 'unit', baseUnitNameAr: unit,
      allowSplitPack: packSize > 1, prescriptionClass, price: { packPrice: price }, barcodes: [{ code: barcode, format: 'Gtin' }], ingredients,
    });
    if (stock.length > 0) {
      const lines = stock.map((s) => ({ medicineId: id, batchNumber: s.batch, expiry: day(s.expires), unitCost: s.cost, units: s.units }));
      await ok(token, 'POST', `/inventory/opening-balances/${await create('/inventory/opening-balances', { lines })}/post`);
    }
    return { id, name: en, arabicName: ar, barcode };
  };
  const goods = {
    painkiller: await make({ ar: 'مسكّن تجريبي 500 مجم', en: 'Demo Painkiller 500 mg', price: 30, ingredients: [painRelief], stock: [{ batch: 'P1180', expires: 500, units: 900, cost: 1.1 }] }),
    vitamin: await make({ ar: 'فيتامين تجريبي', en: 'Demo Vitamin', price: 85, stock: [{ batch: 'V2045', expires: 620, units: 400, cost: 3.1 }] }),
    antibiotic: await make({ ar: 'مضاد حيوي تجريبي', en: 'Demo Antibiotic', price: 120, form: 'CAPSULE', unit: 'كبسولة', prescriptionClass: 'PrescriptionOnly', ingredients: [antibacterial], stock: [{ batch: 'A3310', expires: 450, units: 300, cost: 4.4 }] }),
    feverReducer: await make({ ar: 'خافض حرارة تجريبي 500 مجم', en: 'Demo Fever Reducer 500 mg', price: 34, ingredients: [painRelief] }),
    syrup: await make({ ar: 'شراب سعال تجريبي', en: 'Demo Cough Syrup', price: 45, packSize: 1, form: 'SYRUP', unit: 'زجاجة', stock: [{ batch: 'S0712', expires: 48, units: 14, cost: 31 }, { batch: 'S0940', expires: 400, units: 40, cost: 31 }] }),
    drops: await make({ ar: 'قطرة عين تجريبية', en: 'Demo Eye Drops', price: 38, packSize: 1, form: 'DROPS', unit: 'زجاجة', stock: [{ batch: 'D7719', expires: -9, units: 3, cost: 25 }, { batch: 'D7720', expires: 330, units: 25, cost: 25 }] }),
  };
  // With the same composition, but not linked: the application suggests it.
  await make({ ar: 'أقراص صداع تجريبية 500 مجم', en: 'Demo Headache Tablets 500 mg', price: 28, ingredients: [painRelief], stock: [{ batch: 'H0455', expires: 540, units: 240, cost: 1 }] });
  await ok(token, 'POST', `!/catalog/medicines/${goods.feverReducer.id}/alternatives`, { alternativeMedicineId: goods.painkiller.id, bidirectional: true, note: 'التركيب والتركيز نفسهما' });
  await ok(token, 'PUT', `/inventory/reorder-settings/${goods.vitamin.id}`, { minQuantity: 500, maxQuantity: 900 });
  await ok(token, 'PUT', `/inventory/reorder-settings/${goods.feverReducer.id}`, { minQuantity: 100, maxQuantity: 400 });

  const supplier = 'شركة النيل التجريبية للتوريد';
  await create('!/suppliers', { nameAr: supplier, nameEn: 'Nile Demo Supplies', phone: '0223456789', paymentTermsDays: 30 });
  await create('!/suppliers', { nameAr: 'مخزن الدلتا التجريبي', nameEn: 'Delta Demo Store', paymentTermsDays: 30 });
  return { ...goods, supplier };
}

let sold: Promise<void> | undefined;
/** Sales of the second cashier, whose drawer stays open, one return, and the sales of the two weeks before. */
export const busyDay = (journey: Journey) => (sold ??= work(journey));

async function work(journey: Journey): Promise<void> {
  const s = await shop();
  const [cashier, pharmacist] = [await person(journey, 'secondCashier'), await person(journey, 'pharmacist')];
  const drawer = await openDrawer(cashier, 300);
  const packs = (m: Medicine, quantity: number, more: object = {}) => ({ medicineId: m.id, unit: 'Pack', quantity, ...more });
  await sell(cashier, drawer, 145, [packs(s.painkiller, 2), packs(s.vitamin, 1)], [cash(200)]);
  await sell(cashier, drawer, 170, [packs(s.vitamin, 2)], [card(170)]);
  await sell(cashier, drawer, 83, [packs(s.syrup, 1), packs(s.drops, 1)], [cash(100)]);
  const wrong = await sell(cashier, drawer, 90, [packs(s.syrup, 2)], [cash(100)]);
  await sell(cashier, drawer, 285, [packs(s.vitamin, 3), packs(s.painkiller, 1)], [card(285)]);
  await sell(cashier, drawer, 145, [packs(s.painkiller, 5, { discount: { type: 'Amount', value: 5 } })], [cash(150)], { discountReason: 'عميل دائم' });
  await sell(cashier, drawer, 38, [packs(s.drops, 1)], [cash(50)]);
  await sell(cashier, drawer, 260, [packs(s.vitamin, 2), packs(s.syrup, 2)], [card(260)]);
  const back = await ok<{ id: string; lines: { id: string }[] }>(cashier.token, 'POST', '/sales-returns', { saleId: wrong.id, cashSessionId: drawer, reason: 'اشترى العميل زجاجة زائدة', lines: [{ saleLineId: wrong.lines[0].id, quantityBaseUnits: 1 }] });
  await ok(pharmacist.token, 'POST', `/sales-returns/${back.id}/lines/${back.lines[0].id}/disposition`, { disposition: 'Restocked' });
  await twoWeeksBefore();
}

/** Documents always get the time of now, so earlier days can only be written as stored figures of those days. */
async function twoWeeksBefore(): Promise<void> {
  const client = new pg.Client(postgres(DATABASE));
  await client.connect();
  try {
    const branch = await branchId();
    const sales = [1640, 1385, 1910, 1475, 760, 1820, 1555, 1690, 1240, 2015, 1430, 815, 1765]; // yesterday first
    for (const [i, gross] of sales.entries()) {
      const [discounts, cost, byCard] = [Math.round(gross * 0.02), Math.round(gross * 0.71), Math.round(gross * 0.35)];
      await client.query(
        `INSERT INTO finance.daily_branch_summaries (organization_id, branch_id, business_date, sale_count, gross_sales, discounts, sales_returns, tax_on_sales, tax_reversed, cogs_sold, cogs_restocked, return_loss, write_off_loss, stocktake_variance_value,
           expenses, void_count, voided_amount, return_count, supplier_payments, purchases, supplier_returns, cash_variance_total, cash_received, cash_refunded, card_received, card_refunded, last_recomputed_at)
         SELECT organization_id, id, $2::date, $3, $4, $5, 0, 0, 0, $6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, $7, 0, $8, 0, now() FROM org.branches WHERE id = $1`,
        [branch, day(-1 - i), Math.round(gross / 95), gross, discounts, cost, gross - discounts - byCard, byCard],
      );
    }
    // The check of the night would correct these days, because they have no documents.
    await client.query(
      `INSERT INTO finance.daily_summary_progress (organization_id, branch_id, updated_until, last_night_check) SELECT organization_id, id, now() - interval '2 hours', $2::date FROM org.branches WHERE id = $1
       ON CONFLICT (organization_id, branch_id) DO UPDATE SET last_night_check = EXCLUDED.last_night_check`,
      [branch, day()],
    );
  } finally {
    await client.end();
  }
}

/** What scripts/server/backup.ps1 writes after each backup: one every ten minutes, the last one just now. */
export async function backups(): Promise<void> {
  const client = new pg.Client(postgres(DATABASE));
  await client.connect();
  try {
    await client.query(
      `INSERT INTO platform.backup_runs (started_at, finished_at, status, label, size_bytes, every_minutes)
       SELECT at, at + interval '20 seconds', 'Succeeded', to_char(at, 'YYYYMMDD-HH24MISS'), 48300000 - n * 21000, 10 FROM generate_series(0, 4) AS n, LATERAL (SELECT now() - interval '3 minutes' - n * interval '10 minutes') AS t (at)`,
    );
  } finally {
    await client.end();
  }
}
