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
  const inventory = `/branches/${branch}/inventory`;
  await api(token, 'PUT', `${inventory}/reorder-settings/${medicine.id}`, { minQuantity: 500, maxQuantity: 900 });
  const { items: batches } = await api<{ items: { id: string }[] }>(token, 'GET', `${inventory}/batches?medicineId=${medicine.id}`);
  const { userId } = await api<{ userId: string }>(token, 'GET', '/auth/me');
  return {
    home: '/',
    account: '/settings/account',
    medicines: '/catalog/medicines',
    newMedicine: '/catalog/medicines/new',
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
    receipts: `/b/${branch}/procurement/receipts`,
    newReceipt: `/b/${branch}/procurement/receipts/new`,
    draftReceipt: `/b/${branch}/procurement/receipts/${draft.id}`,
    postedReceipt: `/b/${branch}/procurement/receipts/${posted.id}`,
    purchaseHistory: `/b/${branch}/procurement/purchase-history`,
    stockLevels: `/b/${branch}/stock`,
    stockCard: `/b/${branch}/stock/medicines/${medicine.id}`,
    batches: `/b/${branch}/stock/batches`,
    batch: `/b/${branch}/stock/batches/${batches[0].id}`,
    lowStock: `/b/${branch}/stock/low-stock`,
    reorderLevels: `/b/${branch}/stock/reorder-settings`,
    reconciliation: '/stock/reconciliation',
    users: '/settings/users',
    newUser: '/settings/users/new',
    user: `/settings/users/${userId}`,
    roles: '/settings/roles',
    organization: '/settings/organization',
    organizationSettings: '/settings/organization/settings',
    branch: `/settings/branches/${branch}`,
    branchSettings: `/settings/branches/${branch}/settings`,
    notifications: '/notifications',
    audit: '/audit',
  };
}
