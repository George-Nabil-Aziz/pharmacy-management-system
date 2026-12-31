import { api, branchId, createMedicine, gtin, ownerToken } from './pharmacy.ts';

const key = () => ({ 'Idempotency-Key': crypto.randomUUID() });

/** Stock of a medicine, as an opening balance. */
export async function stockUp(medicineId: string, units = 200, unitCost = 3.5): Promise<void> {
  const token = await ownerToken();
  const url = `/branches/${await branchId()}/inventory/opening-balances`;
  const line = { medicineId, batchNumber: `OB${gtin().slice(-6)}`, expiry: `06/${new Date().getFullYear() + 2}`, unitCost, units };
  const { id } = await api<{ id: string }>(token, 'POST', url, { lines: [line] });
  await api(token, 'POST', `${url}/${id}/post`, undefined, key());
}

/** An open cash session of the user, and one sale of one pack in it. */
export async function sell(token: string, medicineId: string, total: number): Promise<{ sessionId: string; saleId: string }> {
  const branch = `/branches/${await branchId()}`;
  const { id: sessionId } = await api<{ id: string }>(token, 'POST', `${branch}/cash-sessions`, { openingFloat: 200 }, key());
  const sale = await api<{ id: string }>(token, 'POST', `${branch}/sales`, {
    cashSessionId: sessionId, cartId: crypto.randomUUID(), lines: [{ medicineId, unit: 'Pack', quantity: 1 }], payments: [{ method: 'Cash', tenderedAmount: total }], expectedTotal: total,
  }, key());
  return { sessionId, saleId: sale.id };
}

/** The pages of sales, patients, prescriptions, cash and reports, with one record of each. `token` belongs to the owner who opens them. */
export async function otherPages(token: string): Promise<Record<string, string>> {
  const branch = await branchId();
  const medicine = await createMedicine({ packSize: 20, price: { packPrice: 100 }, prescriptionClass: 'OTC' });
  await stockUp(medicine.id);
  const { sessionId, saleId } = await sell(token, medicine.id, 100);
  const category = await api<{ id: string }>(token, 'POST', '/expense-categories', { nameAr: `إيجار ${medicine.id}`, nameEn: `Rent ${medicine.id}` });
  const expense = await api<{ id: string }>(token, 'POST', `/branches/${branch}/expenses`, { expenseCategoryId: category.id, amount: 1200, expenseDate: new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }), paymentMethod: 'BankTransfer', paymentSource: 'External', description: 'Rent of the month' }, key());
  const patient = await api<{ id: string }>(token, 'POST', '/patients', { fullName: 'منى أحمد', mobilePhone: '01012345678', confirmNotDuplicate: true });
  await api(token, 'POST', `/patients/${patient.id}/consents`, { purpose: 'MedicalDataStorage', status: 'Granted', method: 'Verbal' });
  const prescription = await api<{ id: string }>(token, 'POST', `/branches/${branch}/prescriptions`, {
    patientId: patient.id, prescriber: { fullName: 'Dr. Ahmed Samir' }, prescriptionDate: new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }),
    items: [{ medicineId: medicine.id, prescribedQuantity: 1, prescribedUnit: 'Pack' }],
  }, key());
  const b = `/b/${branch}`;
  return {
    pos: `${b}/pos`,
    sales: `${b}/sales`,
    sale: `${b}/sales/${saleId}`,
    newReturn: `${b}/sales/${saleId}/return`,
    returns: `${b}/returns`,
    inspection: `${b}/returns/inspection`,
    cashSessions: `${b}/cash-sessions`,
    cashSession: `${b}/cash-sessions/${sessionId}`,
    closeSession: `${b}/cash-sessions/${sessionId}/close`,
    patients: '/patients',
    newPatient: '/patients/new',
    patient: `/patients/${patient.id}`,
    editPatient: `/patients/${patient.id}/edit`,
    prescriptions: `${b}/prescriptions`,
    newPrescription: `${b}/prescriptions/new`,
    prescription: `${b}/prescriptions/${prescription.id}`,
    prescribers: '/prescribers',
    controlledRegister: `${b}/controlled-register`,
    dailySales: `${b}/reports/sales`,
    profit: `${b}/reports/profit`,
    cashDifferences: `${b}/reports/cash-sessions`,
    stockValue: `${b}/reports/stock`,
    expiringStock: `${b}/reports/expiry`,
    salesAnalysis: `${b}/reports/analysis`,
    returnsReport: `${b}/reports/returns`,
    abcAnalysis: `${b}/reports/abc`,
    salesTrend: `${b}/reports/sales-trend`,
    slowMoving: `${b}/reports/slow-moving`,
    expiryForecast: `${b}/reports/expiry-forecast`,
    operatingSummary: `${b}/reports/operating-summary`,
    expensesReport: `${b}/reports/expenses`,
    taxSummary: `${b}/reports/tax`,
    purchasesReport: `${b}/reports/purchases`,
    losses: `${b}/reports/losses`,
    stockChanges: `${b}/reports/stock-changes`,
    branchComparison: '/reports/branches',
    figures: `${b}/reports/figures`,
    files: '/exports',
    expenses: `${b}/expenses`,
    newExpense: `${b}/expenses/new`,
    expense: `${b}/expenses/${expense.id}`,
    expenseCategories: '/expense-categories',
  };
}
