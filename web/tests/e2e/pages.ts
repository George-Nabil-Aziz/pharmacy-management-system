import { api, branchId, createMedicine, createSupplier, ownerToken, unique } from './pharmacy.ts';

/** Every page of a user who is signed in, with records that exist. */
export async function pages(): Promise<Record<string, string>> {
  const token = await ownerToken();
  const branch = await branchId();
  const medicine = await createMedicine({ tradeNameAr: 'دواء تجريبي طويل الاسم', packSize: 24, storageCondition: 'RoomTemperature' });
  const supplier = await createSupplier();
  await api(token, 'POST', `/suppliers/${supplier.id}/contacts`, { name: 'Sara Contact', phone: '01012345678' });
  const receipts = `/branches/${branch}/goods-receipts`;
  const line = { medicineId: medicine.id, batchNumber: `B${unique()}`, expiryDate: `${new Date().getFullYear() + 2}-06-30`, paidPacks: 5, bonusPacks: 1, unitCostPerPack: 50, discountPercent: 5 };
  const body = { supplierId: supplier.id, supplierDeliveryNoteNumber: 'DN-5531', supplierDeliveryDate: new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }), lines: [line] };
  const draft = await api<{ id: string }>(token, 'POST', receipts, body);
  const posted = await api<{ id: string }>(token, 'POST', receipts, body);
  await api(token, 'POST', `${receipts}/${posted.id}/post`, undefined, { 'Idempotency-Key': crypto.randomUUID() });
  const orders = `/branches/${branch}/purchase-orders`;
  const order = () => api<{ id: string }>(token, 'POST', orders, { supplierId: supplier.id, notes: 'By phone', lines: [{ medicineId: medicine.id, orderedPacks: 10, expectedBonusPacks: 1, expectedUnitCostPerPack: 50 }] }, { 'Idempotency-Key': crypto.randomUUID() });
  const [draftOrder, submittedOrder] = [await order(), await order()];
  await api(token, 'POST', `${orders}/${submittedOrder.id}/submit`);
  const received = await api<{ lines: { id: string }[] }>(token, 'GET', `${receipts}/${posted.id}`);
  const invoice = { supplierId: supplier.id, invoiceDate: body.supplierDeliveryDate, supplierStatedTotal: 60, notes: 'Price raised', lines: [{ goodsReceiptLineId: received.lines[0].id, invoicedPacks: 1, unitCostPerPack: 55, discountPercent: 5 }] };
  const invoices = `/branches/${branch}/supplier-invoices`;
  const draftInvoice = await api<{ id: string }>(token, 'POST', invoices, { ...invoice, supplierInvoiceNumber: `S-${unique()}` });
  const postedInvoice = await api<{ id: string }>(token, 'POST', invoices, { ...invoice, supplierInvoiceNumber: `S-${unique()}` });
  await api(token, 'POST', `${invoices}/${postedInvoice.id}/post`, { varianceReason: 'The supplier raised the price' }, { 'Idempotency-Key': crypto.randomUUID() });
  const payment = await api<{ id: string }>(token, 'POST', `/branches/${branch}/supplier-payments`, { supplierId: supplier.id, paymentDate: body.supplierDeliveryDate, method: 'Cash', amount: 250 }, { 'Idempotency-Key': crypto.randomUUID() });
  const inventory = `/branches/${branch}/inventory`;
  const opening = await api<{ id: string }>(token, 'POST', `${inventory}/opening-balances`, { lines: [{ medicineId: medicine.id, batchNumber: `C${unique()}`, expiry: line.expiryDate, unitCost: 100, units: 20, sellingPriceOverride: 95 }] });
  const { items } = await api<{ items: { id: string }[] }>(token, 'GET', `${inventory}/batches?medicineId=${medicine.id}`);
  const adjustment = { lines: [{ batchId: items[0].id, direction: 'Increase', quantity: 100, reasonCode: 'Other', note: 'Found behind the shelf' }, { newBatch: { medicineId: medicine.id, batchNumber: `D${unique()}`, expiry: line.expiryDate, unitCost: 100 }, quantity: 20, reasonCode: 'FoundStock' }] };
  const draftAdjustment = await api<{ id: string }>(token, 'POST', `${inventory}/adjustments`, adjustment);
  const pending = await api<{ id: string }>(token, 'POST', `${inventory}/adjustments`, adjustment);
  await api(token, 'POST', `${inventory}/adjustments/${pending.id}/submit`, undefined, { 'Idempotency-Key': crypto.randomUUID() });
  const writeOff = await api<{ id: string }>(token, 'POST', `${inventory}/write-offs`, { type: 'Damaged', lines: [{ batchId: items[0].id, quantity: 1, note: 'Broken during delivery' }] });
  await api(token, 'PUT', `${inventory}/reorder-settings/${medicine.id}`, { minQuantity: 500, maxQuantity: 900 });
  const returns = `/branches/${branch}/supplier-returns`;
  const goingBack = { supplierId: supplier.id, reasonCode: 'Damaged', notes: 'Agreed with the representative', lines: [{ medicineId: medicine.id, quantity: 24 }] };
  const draftReturn = await api<{ id: string }>(token, 'POST', returns, goingBack, { 'Idempotency-Key': crypto.randomUUID() });
  const postedReturn = await api<{ id: string }>(token, 'POST', returns, goingBack, { 'Idempotency-Key': crypto.randomUUID() });
  await api(token, 'POST', `${returns}/${postedReturn.id}/post`, undefined, { 'Idempotency-Key': crypto.randomUUID() });
  const stocktakes = `${inventory}/stocktakes`;
  const draftStocktake = await api<{ id: string }>(token, 'POST', stocktakes, { type: 'Cycle', medicineIds: [medicine.id] });
  const counting = await api<{ id: string; etag: string }>(token, 'POST', stocktakes, { type: 'Cycle', note: 'Shelf 3', medicineIds: [medicine.id] });
  await api(token, 'POST', `${stocktakes}/${counting.id}/start`, undefined, { 'If-Match': counting.etag });
  const { userId } = await api<{ userId: string }>(token, 'GET', '/auth/me');
  return {
    home: '/',
    account: '/settings/account',
    medicines: '/catalog/medicines',
    newMedicine: '/catalog/medicines/new',
    importMedicines: '/catalog/medicines/import',
    medicine: `/catalog/medicines/${medicine.id}`,
    editMedicine: `/catalog/medicines/${medicine.id}/edit`,
    manufacturers: '/catalog/reference-data/manufacturers',
    ingredients: '/catalog/reference-data/active-ingredients',
    categories: '/catalog/reference-data/categories',
    dosageForms: '/catalog/reference-data/dosage-forms',
    taxCategories: '/catalog/reference-data/tax-categories',
    suppliers: '/suppliers',
    newSupplier: '/suppliers/new',
    supplier: `/suppliers/${supplier.id}`,
    editSupplier: `/suppliers/${supplier.id}/edit`,
    purchaseOrders: `/b/${branch}/procurement/purchase-orders`,
    newPurchaseOrder: `/b/${branch}/procurement/purchase-orders/new`,
    draftPurchaseOrder: `/b/${branch}/procurement/purchase-orders/${draftOrder.id}`,
    submittedPurchaseOrder: `/b/${branch}/procurement/purchase-orders/${submittedOrder.id}`,
    receipts: `/b/${branch}/procurement/receipts`,
    newReceipt: `/b/${branch}/procurement/receipts/new`,
    draftReceipt: `/b/${branch}/procurement/receipts/${draft.id}`,
    postedReceipt: `/b/${branch}/procurement/receipts/${posted.id}`,
    supplierInvoices: `/b/${branch}/procurement/supplier-invoices`,
    newSupplierInvoice: `/b/${branch}/procurement/supplier-invoices/new`,
    invoiceOfReceipt: `/b/${branch}/procurement/supplier-invoices/new?supplierId=${supplier.id}&receiptId=${posted.id}`,
    draftSupplierInvoice: `/b/${branch}/procurement/supplier-invoices/${draftInvoice.id}`,
    postedSupplierInvoice: `/b/${branch}/procurement/supplier-invoices/${postedInvoice.id}`,
    shelfLabels: `/b/${branch}/catalog/shelf-labels?medicine=${medicine.id}`,
    purchaseSuggestions: `/b/${branch}/procurement/suggestions`,
    supplierPerformance: `/b/${branch}/procurement/supplier-performance`,
    supplierPrices: `/b/${branch}/procurement/supplier-prices?medicineId=${medicine.id}`,
    purchaseHistory: `/b/${branch}/procurement/purchase-history`,
    supplierReturns: `/b/${branch}/procurement/supplier-returns`,
    newSupplierReturn: `/b/${branch}/procurement/supplier-returns/new`,
    draftSupplierReturn: `/b/${branch}/procurement/supplier-returns/${draftReturn.id}`,
    postedSupplierReturn: `/b/${branch}/procurement/supplier-returns/${postedReturn.id}`,
    supplierPayments: `/b/${branch}/procurement/supplier-payments`,
    newSupplierPayment: `/b/${branch}/procurement/supplier-payments/new?supplierId=${supplier.id}`,
    supplierPayment: `/b/${branch}/procurement/supplier-payments/${payment.id}`,
    supplierAging: `/b/${branch}/reports/supplier-aging`,
    openingBalances: `/b/${branch}/inventory/opening-balances`,
    newOpeningBalance: `/b/${branch}/inventory/opening-balances/new`,
    importOpeningBalance: `/b/${branch}/inventory/opening-balances/import`,
    draftOpeningBalance: `/b/${branch}/inventory/opening-balances/${opening.id}`,
    stocktakes: `/b/${branch}/inventory/stocktakes`,
    newStocktake: `/b/${branch}/inventory/stocktakes/new`,
    draftStocktake: `/b/${branch}/inventory/stocktakes/${draftStocktake.id}`,
    countingStocktake: `/b/${branch}/inventory/stocktakes/${counting.id}`,
    adjustments: `/b/${branch}/inventory/adjustments`,
    draftAdjustment: `/b/${branch}/inventory/adjustments/${draftAdjustment.id}`,
    pendingAdjustment: `/b/${branch}/inventory/adjustments/${pending.id}`,
    writeOffs: `/b/${branch}/inventory/write-offs`,
    draftWriteOff: `/b/${branch}/inventory/write-offs/${writeOff.id}`,
    stockLevels: `/b/${branch}/stock`,
    stockCard: `/b/${branch}/stock/medicines/${medicine.id}`,
    batches: `/b/${branch}/stock/batches`,
    batch: `/b/${branch}/stock/batches/${items[0].id}`,
    lowStock: `/b/${branch}/stock/low-stock`,
    reorderLevels: `/b/${branch}/stock/reorder-settings`,
    reconciliation: '/stock/reconciliation',
    users: '/settings/users',
    newUser: '/settings/users/new',
    user: `/settings/users/${userId}`,
    roles: '/settings/roles',
    newRole: '/settings/roles/new',
    organization: '/settings/organization',
    organizationSettings: '/settings/organization/settings',
    branch: `/settings/branches/${branch}`,
    branchSettings: `/settings/branches/${branch}/settings`,
    notifications: '/notifications',
    notificationRules: '/settings/notification-rules',
    operations: '/settings/operations',
    audit: '/audit',
    auditActivity: '/audit/activity',
    auditCheck: '/audit/chain',
    suspiciousActivity: '/audit/suspicious',
  };
}
