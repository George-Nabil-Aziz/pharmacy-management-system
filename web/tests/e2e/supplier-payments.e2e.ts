import pg from 'pg';
import { DATABASE, postgres } from './environment.ts';
import { api, branchId, createSupplier, expect, ownerToken, test, unique } from './pharmacy.ts';

/** A posted invoice of a supplier, written directly: this journey is about paying it, not about posting it. */
async function postedInvoice(supplierId: string, total: number, dueInDays: number): Promise<string> {
  const number = `INV-${unique()}`;
  const client = new pg.Client(postgres(DATABASE));
  await client.connect();
  try {
    await client.query(
      `WITH posted AS (
         INSERT INTO procurement.supplier_invoices (id, organization_id, branch_id, supplier_id, status, number, supplier_invoice_number, invoice_date, due_date, supplier_stated_total, subtotal_net, tax_amount, total_amount,
           business_date, posted_at, posted_by, created_at, created_by, updated_at, updated_by)
         SELECT gen_random_uuid(), s.organization_id, $2, s.id, 'Posted', 'S' || $3::text, $3, current_date - 60, current_date + $5::integer, $4, $4, 0, $4, current_date - 1, now(), s.created_by, now(), s.created_by, now(), s.created_by
         FROM procurement.suppliers s WHERE s.id = $1 RETURNING *)
       INSERT INTO procurement.supplier_ledger_entries (id, organization_id, branch_id, supplier_id, entry_type, debit, credit, source_document_type, source_document_id, document_number, business_date, occurred_at, user_id)
       SELECT gen_random_uuid(), organization_id, branch_id, supplier_id, 'Invoice', 0, total_amount, 'SupplierInvoice', id, number, business_date, now(), posted_by FROM posted`,
      [supplierId, await branchId(), number, total, dueInDays],
    );
  } finally {
    await client.end();
  }
  return number;
}

/** The amount, whatever the currency and the marks of its direction around it are. */
const amount = (value: string) => new RegExp(`(^|[^\\d.,])${value.replaceAll('.', '\\.')}`);

// US-05-18-AC1, US-05-19-AC1, US-05-20-AC1, US-05-21-AC1
test('an accountant opens the account of a supplier and pays it, and a manager takes the payment back', async ({ journey, page }) => {
  const supplier = await createSupplier();
  const [accountant, manager] = [await journey.user('ACCOUNTANT'), await journey.user('MANAGER')];
  const dialog = page.getByRole('dialog');
  const account = page.getByRole('region', { name: journey.t('supplierPayments:accountTitle'), exact: true });
  await journey.signIn(accountant.email);
  await page.goto(`/suppliers/${supplier.id}`);

  await journey.button('supplierPayments:opening.record').click();
  await dialog.getByLabel(journey.t('supplierPayments:amountInput', { currency: 'EGP' })).fill('1000');
  await dialog.getByLabel(journey.t('supplierPayments:opening.asOf')).fill(new Date(Date.now() - 40 * 86_400_000).toISOString().slice(0, 10));
  await journey.button('common:save', dialog).click();
  await expect(journey.text('supplierPayments:messages.opened')).toBeVisible();
  await expect(account.getByRole('table')).toContainText(amount('1,000.00'));

  const late = await postedInvoice(supplier.id, 500, -10);
  const next = await postedInvoice(supplier.id, 300, 20);
  await journey.link('supplierPayments:new', account).click();
  await page.getByLabel(journey.t('supplierPayments:amountInput', { currency: 'EGP' })).fill('600');
  await expect(page.getByLabel(journey.t('supplierPayments:toPayOf', { number: late }))).toHaveValue('500');
  await expect(page.getByLabel(journey.t('supplierPayments:toPayOf', { number: next }))).toHaveValue('100');
  await page.getByLabel(journey.t('supplierPayments:toPayOf', { number: next })).fill('50');
  await journey.field('supplierPayments:method').selectOption('BankTransfer');
  await journey.field('supplierPayments:bankReference').fill('TR-44');
  await journey.button('supplierPayments:record').click();
  await expect(journey.text('supplierPayments:messages.recorded')).toBeVisible();
  const payment = page.url();

  // What was left is used for the second invoice.
  await journey.button('supplierPayments:allocate').click();
  await expect(dialog.getByLabel(journey.t('supplierPayments:toPayOf', { number: next }))).toHaveValue('50');
  await journey.button('supplierPayments:allocate', dialog).click();
  await expect(journey.text('supplierPayments:messages.allocated')).toBeVisible();
  await expect(journey.button('supplierPayments:reverse')).toHaveCount(0); // not for an accountant

  await journey.menu('supplierAging').click();
  const row = page.getByRole('row').filter({ hasText: supplier.name });
  await expect(row).toContainText(amount('1,200.00')); // 1,000 + 800 - 600
  await expect(row.getByRole('cell', { name: '200.00', exact: true })).toBeVisible(); // what is left of the second invoice
  await journey.button('navigation:signOut').click();

  await journey.signIn(manager.email);
  await page.goto(payment);
  await journey.button('supplierPayments:reverse').click();
  await journey.field('common:reason', dialog).fill('The bank refused the transfer');
  await journey.button('supplierPayments:reverse', dialog).click();
  await expect(journey.text('supplierPayments:messages.reversed')).toBeVisible();
  await page.getByRole('main').getByRole('link', { name: supplier.name }).click();
  await expect(account.getByRole('status')).toContainText(amount('1,800.00'));
  await expect(account.getByRole('table')).toContainText(journey.t('supplierPayments:types.PaymentReversal'));

  const statement = await api<{ closingBalance: number }>(await ownerToken(), 'GET', `/suppliers/${supplier.id}/ledger`);
  expect(statement.closingBalance).toBe(1800);
});
