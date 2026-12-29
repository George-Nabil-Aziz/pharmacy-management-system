// Fills a freshly installed pharmacy through its API, as a user would: medicines, opening stock, sales, a patient, and
// prescriptions with pictures, and an expense with its receipt. For rehearsals and the proof of the restore, never for a real pharmacy: all names are invented.
//   node sample-data.mjs <http://127.0.0.1:port> <definition.json> [medicines=60] [sales=40] [pictures=5]
// The owner gets the password "<temporary password>-x" (the temporary one must be changed).
import { randomUUID, randomBytes } from 'node:crypto';
import fs from 'node:fs';

const [url, definition, medicines = '60', sales = '40', pictures = '5'] = process.argv.slice(2);
const { owner } = JSON.parse(fs.readFileSync(definition, 'utf8'));
let token = null;

async function call(method, path, body, form) {
  const headers = { 'X-Requested-With': 'XMLHttpRequest', 'Idempotency-Key': randomUUID(), ...(token && { Authorization: `Bearer ${token}` }), ...(!form && { 'Content-Type': 'application/json' }) };
  for (;;) {
    const response = await fetch(`${url}/api/v1${path}`, { method, headers, body: form ?? (body && JSON.stringify(body)) });
    const text = await response.text();
    if (response.status === 429) { await new Promise((r) => setTimeout(r, 5000)); continue; } // the limit per user also applies here
    if (!response.ok) throw new Error(`${method} ${path}: ${response.status} ${text}`);
    return text ? JSON.parse(text) : null;
  }
}

token = (await call('POST', '/auth/login', { email: owner.email, password: owner.temporaryPassword })).accessToken;
await call('POST', '/auth/password/change', { currentPassword: owner.temporaryPassword, newPassword: `${owner.temporaryPassword}-x` });
token = (await call('POST', '/auth/login', { email: owner.email, password: `${owner.temporaryPassword}-x` })).accessToken;
const branch = `/branches/${(await call('GET', '/auth/me')).branches[0].id}`;

const category = (await call('POST', '/catalog/categories', { nameEn: 'Pain relief', nameAr: 'مسكنات' })).id;
const forms = await call('GET', '/catalog/dosage-forms');
const dosageFormId = (forms.items ?? forms)[0].id;
const ids = [];
for (let i = 1; i <= Number(medicines); i++) {
  ids.push((await call('POST', '/catalog/medicines', { tradeNameEn: `Sample medicine ${i}`, tradeNameAr: `دواء تجريبي ${i}`, categoryId: category, dosageFormId, prescriptionClass: 'OTC', packSize: 10, baseUnitNameEn: 'tablet', allowSplitPack: true, price: { packPrice: 10 + i } })).id);
}

const lines = ids.map((medicineId, i) => ({ medicineId, batchNumber: `B${i + 1}`, expiry: '12/2031', unitCost: 0.75, units: 500 }));
const opening = await call('POST', `${branch}/inventory/opening-balances`, { note: 'Sample', lines });
await call('POST', `${branch}/inventory/opening-balances/${opening.id}/post`);

const cashSessionId = (await call('POST', `${branch}/cash-sessions`, { openingFloat: 200 })).id;
for (let i = 0; i < Number(sales); i++) {
  const cart = [{ medicineId: ids[i % ids.length], unit: 'Pack', quantity: 1 + (i % 3) }, { medicineId: ids[(i + 7) % ids.length], unit: 'Pack', quantity: 1 }];
  const expectedTotal = cart.reduce((sum, l) => sum + (11 + ids.indexOf(l.medicineId)) * l.quantity, 0);
  await call('POST', `${branch}/sales`, { cashSessionId, lines: cart, payments: [{ method: 'Cash', tenderedAmount: expectedTotal }], expectedTotal });
}

const patientId = (await call('POST', '/patients', { fullName: 'مريض تجريبي', mobilePhone: '01000000000' })).id;
for (let i = 0; i < Number(pictures); i++) {
  const prescription = await call('POST', `${branch}/prescriptions`, { patientId, prescriber: { fullName: 'Dr. Sample' }, prescriptionDate: new Date(Date.now() - 86400000).toISOString().slice(0, 10) });
  const form = new FormData();
  form.append('file', new Blob([Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), randomBytes(200000)])], { type: 'image/jpeg' }), 'rx.jpg');
  await call('POST', `${branch}/prescriptions/${prescription.id}/attachments`, null, form);
}
// Receipts are in another table than the pictures of prescriptions, and the backup must have both.
const expenseCategoryId = (await call('POST', '/expense-categories', { nameEn: 'Electricity', nameAr: 'كهرباء' })).id;
const today = new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' });
const expense = await call('POST', `${branch}/expenses`, { expenseCategoryId, amount: 150, expenseDate: today, paymentMethod: 'Cash', paymentSource: 'External', description: 'Sample bill' });
const receipt = new FormData();
receipt.append('file', new Blob([Buffer.concat([Buffer.from('%PDF-1.7 '), randomBytes(50000)])], { type: 'application/pdf' }), 'bill.pdf');
await call('POST', `${branch}/expenses/${expense.id}/attachments`, null, receipt);
console.log(`${medicines} medicines with stock, ${sales} sales, ${pictures} prescriptions with a picture, 1 expense with its receipt`);
