import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { dayIn } from '../../lib/format';
import { api, openAs, stubApi } from '../../test/app';
import type { Attachment, Prescription, PrescriptionItem, PrescriptionListItem, Status, Substitution } from './prescriptions';
import type { PrescriptionAlerts } from './alerts';
import type { Prescriber } from './prescribers';

stubApi();

const READ = 'prescriptions.prescriptions.read';
const manager = [READ, 'patients.profiles.read'];
const cashier = [...manager, 'prescriptions.prescriptions.create', 'catalog.medicines.read'];
const pharmacist = [...cashier, 'prescriptions.prescriptions.verify', 'prescriptions.prescriptions.cancel'];
const owner = [...pharmacist, 'prescriptions.prescribers.manage'];

const LIST = '/branches/b1/prescriptions';
const RX = `${LIST}/rx1`;
const PAGE = '/b/b1/prescriptions/rx1';

const amoxil: PrescriptionItem = {
  id: 'i1', lineNo: 1, medicineId: 'm1', medicineNameEn: 'Amoxil', medicineNameAr: null, strengthText: '500 mg', prescriptionClass: 'PrescriptionOnly', freeTextMedicineName: null, isResolved: true,
  dosage: '1 capsule', frequency: 'every 8 hours', durationDays: 7, route: 'Oral', instructions: null, prescribedQuantity: 2, prescribedUnit: 'Pack', prescribedQuantityBaseUnits: 40,
  dispensedQuantityBaseUnits: 0, remainingQuantityBaseUnits: 40, availableQuantityBaseUnits: 40, substitutions: [],
};
const augmentin: PrescriptionItem = {
  ...amoxil, id: 'i2', lineNo: 2, medicineId: null, medicineNameEn: null, strengthText: null, prescriptionClass: null, freeTextMedicineName: 'Augmentin 1g', isResolved: false, prescribedQuantity: 1,
  prescribedQuantityBaseUnits: null, remainingQuantityBaseUnits: null, availableQuantityBaseUnits: null,
};
const photo: Attachment = { attachmentId: 'a1', contentType: 'image/jpeg', sizeBytes: 3 * 1024 * 1024, scanStatus: 'NotScanned', uploadedAt: '2026-12-24T08:00:00Z', isDuplicate: false };
const draft: Prescription = {
  id: 'rx1', branchId: 'b1', number: 'CAI01-RX-2026-000001', status: 'Draft', patientId: 'p1', patientName: 'هالة محمود', prescriberId: 'd1', prescriberNameSnapshot: 'Dr. Ahmed Samir', prescriberLicenseSnapshot: '12345',
  prescriptionDate: dayIn('Africa/Cairo', -2), validityDays: 30, expiresOn: dayIn('Africa/Cairo', 28), notes: null, refillsAllowed: 0, refillsUsed: 0, verifiedAt: null, createdAt: '2026-12-24T07:00:00Z', items: [amoxil], removedItems: [], attachments: [], dispensingRecords: [],
  history: [{ fromStatus: null, toStatus: 'Draft', changedByName: 'منى عادل', changedAt: '2026-12-24T07:00:00Z', reason: null }],
};
const verified: Prescription = {
  ...draft, status: 'Verified', verifiedAt: '2026-12-24T09:00:00Z', attachments: [photo],
  history: [...draft.history, { fromStatus: 'PendingVerification', toStatus: 'Verified', changedByName: 'سارة عادل', changedAt: '2026-12-24T09:00:00Z', reason: null }],
};
const samir: Prescriber = { id: 'd1', fullName: 'Dr. Ahmed Samir', specialty: 'Internal Medicine', clinicName: null, phone: '01001234567', licenseNumber: '12345', isActive: true, eTag: '7' };
const page = <T,>(items: T[], totalCount = items.length) => ({ items, page: 1, pageSize: 25, totalCount });

/** The prescription on the server; tests change it to what the next answer should be. */
let server: { rx: Prescription; etag: string };
let alerts: PrescriptionAlerts;

beforeEach(() => {
  server = { rx: draft, etag: '1' };
  alerts = { status: 'Checked', mode: 'Warn', alerts: [], unmatchedFreeTextAllergyCount: 0, medicinesWithoutIngredients: [] };
  api.on(`GET ${RX}`, () => ({ body: server.rx, etag: server.etag }));
  api.on(`GET ${RX}/alerts`, () => ({ body: alerts }));
  api.on('GET /prescribers', () => ({ body: page([samir]) }));
  api.on('GET /patients', () => ({ body: page([{ id: 'p1', patientCode: 'PAT-000001', fullName: 'هالة محمود', maskedPhone: '•••••••5678', ageYears: 46, status: 'Active' }]) }));
  api.on('GET /catalog/medicines/search', () => ({ body: { items: [{ id: 'm2', tradeNameEn: 'Augmentin', tradeNameAr: null, strengthText: '1 g', dosageForm: { en: 'Tablet', ar: 'قرص' } }] } }));
  URL.createObjectURL = vi.fn(() => 'blob:picture');
  URL.revokeObjectURL = vi.fn();
});
const open = (rx: Prescription, permissions: string[], path = PAGE, language: 'ar' | 'en' = 'en') => {
  server.rx = rx;
  return openAs(path, { permissions }, language);
};
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const main = () => within(screen.getByRole('main'));
const pick = async (scope: Pick<typeof screen, 'getByRole' | 'findByRole'>, label: string | RegExp, text: string, option: RegExp) => {
  await userEvent.type(scope.getByRole('combobox', { name: label }), text);
  await userEvent.click(await scope.findByRole('option', { name: option }));
};

describe('prescription list', () => {
  const row: PrescriptionListItem = { id: 'rx1', branchId: 'b1', number: draft.number, prescriptionDate: '2026-12-20', status: 'PartiallyDispensed', patientId: 'p1', patientName: 'هالة محمود', prescriberName: 'Dr. Ahmed Samir', itemCount: 3, remainingItemCount: 2 };

  // US-08-09-AC1
  it('filters in the address and reads no details', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([row], 60) }));
    openAs('/b/b1/prescriptions?status=PartiallyDispensed', { permissions: cashier });
    expect(await screen.findByRole('link', { name: draft.number })).toHaveAttribute('href', PAGE);
    expect(screen.getByRole('link', { name: 'Register a prescription' })).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Dispensing'), 'Something remains');
    await userEvent.click(button('Next'));
    await waitFor(() => expect(Object.fromEntries(api.sent(`GET ${LIST}`).at(-1)!.url.searchParams)).toEqual({ status: 'PartiallyDispensed', hasRemaining: 'true', page: '2' }));
    await userEvent.type(screen.getByLabelText('Search by the whole number'), 'cai01-rx-٢٠٢٦-000001');
    await waitFor(() => expect(api.sent(`GET ${LIST}`).at(-1)!.url.searchParams.get('number')).toBe(draft.number));
    expect(api.sent(`GET ${RX}`)).toHaveLength(0);
  });

  it('finds the prescriptions of a patient and keeps the name out of the address', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([row]) }));
    api.on('GET /patients/p1', () => ({ body: { id: 'p1', fullName: 'هالة محمود' } }));
    openAs('/b/b1/prescriptions', { permissions: [...manager, 'patients.medical.read'] });
    await screen.findByRole('link', { name: draft.number });
    expect(screen.queryByRole('link', { name: 'Register a prescription' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByText('More filters'));
    await pick(screen, 'Patient', 'هالة', /هالة/);
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Patient' })).toHaveValue('هالة محمود'));
    expect(window.location.search).toBe('?patientId=p1');
    await pick(screen, 'Prescriber', 'ahmed', /Samir/);
    await waitFor(() => expect(api.sent(`GET ${LIST}`).at(-1)!.url.searchParams.get('prescriberId')).toBe('d1'));
  });

  // US-07-11-AC2
  it('has no filter for a patient without the permission for medical data', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([row]) }));
    openAs('/b/b1/prescriptions', { permissions: cashier });
    await userEvent.click(await screen.findByText('More filters'));
    expect(screen.getByRole('combobox', { name: 'Prescriber' })).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Patient' })).not.toBeInTheDocument();
  });

  // US-08-09-AC4, US-07-11-AC1
  it('shows the prescriptions of a patient on the patient page, each in its branch', async () => {
    api.on('GET /patients/p1', () => ({ body: { id: 'p1', patientCode: 'PAT-000001', fullName: 'هالة محمود', mobilePhone: '+201012345678', status: 'Active', ageYears: null } }));
    api.on('GET /patients/p1/consents', () => ({ body: { effective: { MedicalDataStorage: null, Notifications: null }, items: [] } }));
    api.on('GET /patients/p1/prescriptions', () => ({ body: page([{ ...row, branchId: 'b2' }]) }));
    openAs('/patients/p1', { permissions: [...manager, 'patients.medical.read'] });
    const open = await screen.findByRole('button', { name: 'Show the prescriptions' });
    expect(api.sent('GET /patients/p1/prescriptions')).toHaveLength(0);
    await userEvent.click(open);
    expect(await screen.findByRole('link', { name: draft.number })).toHaveAttribute('href', '/b/b2/prescriptions/rx1');
  });
});

describe('registration', () => {
  const start = async (language: 'ar' | 'en' = 'en') => {
    api.on(`POST ${LIST}`, () => ({ status: 201, body: draft, etag: '1' }));
    openAs('/b/b1/prescriptions/new', { permissions: cashier }, language);
    await screen.findByRole('heading', { level: 1 });
  };

  // US-08-03-AC1, US-08-04-AC1
  it('registers a draft with a patient, a known prescriber and an item in packs', async () => {
    await start();
    await pick(screen, 'Patient (optional)', 'هالة', /هالة/);
    await pick(screen, 'Prescriber', 'ahmed', /Samir/);
    await pick(screen, 'Medicine', 'aug', /Augmentin · 1 g · Tablet/);
    await userEvent.type(screen.getByLabelText('Quantity'), '٢');
    await userEvent.type(screen.getByLabelText('Dose'), '500 mg');
    await userEvent.type(screen.getByLabelText('How often'), 'every 8 hours');
    await userEvent.type(screen.getByLabelText('Days'), '7');
    await userEvent.selectOptions(screen.getByLabelText('Route'), 'By mouth');
    await userEvent.type(screen.getByLabelText('Instructions'), 'after meals');
    await userEvent.click(button('Save the prescription'));

    expect(await screen.findByText(/saved as a draft/)).toBeInTheDocument();
    expect(window.location.pathname).toBe(PAGE);
    expect(api.sent(`GET ${RX}`)).toHaveLength(0); // the answer is shown; reading it again would be logged again
    const [sent] = api.sent(`POST ${LIST}`);
    expect(sent.headers.get('Idempotency-Key')).toBeTruthy();
    expect(sent.body).toEqual({
      patientId: 'p1', prescriberId: 'd1', prescriber: null, prescriptionDate: dayIn('Africa/Cairo'), notes: '',
      items: [{ medicineId: 'm2', freeTextMedicineName: null, prescribedQuantity: 2, prescribedUnit: 'Pack', dosage: '500 mg', frequency: 'every 8 hours', durationDays: 7, route: 'Oral', instructions: 'after meals' }],
    });
  });

  it('asks before typed items are lost', async () => {
    await start();
    await userEvent.type(screen.getByLabelText('Dose'), '500 mg');
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Stay on this page' }));
    expect(screen.getByLabelText('Dose')).toHaveValue('500 mg');
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Leave without saving' }));
    await waitFor(() => expect(window.location.pathname).toBe('/b/b1/prescriptions'));
  });

  // US-08-03-AC2, US-08-04-AC2, US-08-04-AC3
  it('registers a new prescriber and a medicine that is only a text', async () => {
    await start('ar');
    await userEvent.selectOptions(screen.getByLabelText('اختيار الطبيب'), 'طبيب جديد');
    await userEvent.type(screen.getByLabelText('اسم الطبيب'), 'د. منى عادل');
    await userEvent.type(screen.getByLabelText('الهاتف'), '0223456789');
    await userEvent.selectOptions(screen.getByLabelText('طريقة التسجيل'), 'اسم مكتوب');
    await userEvent.type(screen.getByLabelText('اسم الدواء كما في الروشتة'), 'Augmentin 1g');
    await userEvent.type(screen.getByLabelText('الكمية'), '1');
    await userEvent.click(button('حفظ الروشتة'));
    await waitFor(() => expect(api.sent(`POST ${LIST}`)).toHaveLength(1));
    const body = api.sent(`POST ${LIST}`)[0].body as { prescriberId: unknown; prescriber: unknown; items: unknown[] };
    expect(body.prescriberId).toBeNull();
    expect(body.prescriber).toEqual({ fullName: 'د. منى عادل', specialty: '', clinicName: '', phone: '0223456789', licenseNumber: '' });
    expect(body.items[0]).toMatchObject({ medicineId: null, freeTextMedicineName: 'Augmentin 1g', prescribedQuantity: 1, durationDays: null, route: null });
  });

  // US-08-03-AC3, US-08-04-AC4
  it('refuses a wrong date and a wrong quantity before sending, all at once', async () => {
    await start();
    fireEvent.change(screen.getByLabelText('Prescription date'), { target: { value: dayIn('Africa/Cairo', 1) } });
    await userEvent.type(screen.getByLabelText('Quantity'), '0');
    await userEvent.click(button('Save the prescription'));
    expect(await screen.findByText('The prescription date cannot be after today.')).toBeInTheDocument();
    expect(screen.getByLabelText('Quantity')).toHaveAccessibleDescription(/^Enter a whole number/);
    expect(screen.getByRole('combobox', { name: 'Prescriber' })).toHaveAccessibleDescription('This field is required.');
    expect(screen.getByRole('combobox', { name: 'Medicine' })).toHaveAccessibleDescription('This field is required.');
    fireEvent.change(screen.getByLabelText('Prescription date'), { target: { value: dayIn('Africa/Cairo', -31) } });
    expect(await screen.findByText(/too old/)).toBeInTheDocument();
    expect(api.sent(`POST ${LIST}`)).toHaveLength(0);
  });

  // US-08-04-AC6
  it('shows a refused medicine under its item', async () => {
    await start();
    api.on(`POST ${LIST}`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.MEDICINE_INVALID', errors: { 'items[0].medicineId': ['PRESCRIPTIONS.MEDICINE_INVALID'] } } }));
    await pick(screen, 'Prescriber', 'ahmed', /Samir/);
    await pick(screen, 'Medicine', 'aug', /Augmentin/);
    await userEvent.type(screen.getByLabelText('Quantity'), '1');
    await userEvent.click(button('Save the prescription'));
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Medicine' })).toHaveAccessibleDescription(/not found or is inactive/));
  });
});

describe('prescription page', () => {
  it('shows an unresolved item, the unverified licence and one logged reading', async () => {
    open({ ...draft, items: [amoxil, augmentin] }, manager, PAGE, 'ar');
    expect(await screen.findByRole('heading', { name: draft.number })).toBeInTheDocument();
    expect(screen.getByText('يجب تحديد الدواء قبل المراجعة')).toBeInTheDocument();
    expect(screen.getByText('رقم الترخيص (غير مُتحقق منه)')).toBeInTheDocument();
    expect(screen.getByText('الإجمالي بالوحدات: 40')).toBeInTheDocument();
    expect(api.sent(`GET ${RX}`)).toHaveLength(1);
  });

  it('only shows it to a manager', async () => {
    open({ ...draft, attachments: [photo] }, manager);
    await screen.findByRole('heading', { name: draft.number });
    expect(main().getAllByRole('button').map((b) => b.getAttribute('aria-label') ?? b.textContent)).toEqual(['Show Photo 1']);
  });

  // US-08-07-AC1, US-08-08-AC7, US-08-10-AC4
  it('lets a cashier edit and submit, but not verify or cancel', async () => {
    open(draft, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Send for verification' }));
    api.on(`POST ${RX}/submit`, () => ({ body: { ...draft, status: 'PendingVerification' }, etag: '2' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Send for verification' }));
    expect(await screen.findByText('The prescription is waiting for a pharmacist to verify it.')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/submit`)[0].headers.get('If-Match')).toBe('1');
    expect(button('Edit the details')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Verify' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel the prescription' })).not.toBeInTheDocument();
  });

  // US-08-07-AC2, US-08-07-AC3
  it('explains why it cannot be submitted', async () => {
    open({ ...draft, items: [], patientId: null, patientName: null }, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Send for verification' }));
    api.on(`POST ${RX}/submit`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.NO_ITEMS' } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Send for verification' }));
    expect(await dialog().findByRole('alert')).toHaveTextContent('Add at least one item.');
    api.on(`POST ${RX}/submit`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.PATIENT_REQUIRED' } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Send for verification' }));
    await waitFor(() => expect(dialog().getByRole('alert')).toHaveTextContent(/needs a patient/));
  });

  // US-08-03-AC4
  it('warns before a verified prescription is edited, and shows that it waits again', async () => {
    open(verified, cashier);
    await screen.findByText('سارة عادل', { selector: 'dd bdi' });
    await userEvent.click(button('Edit the details'));
    expect(dialog().getByText(/already verified this prescription/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Notes'), 'Second page is missing');
    api.on(`PATCH ${RX}`, () => ({
      body: { ...verified, status: 'PendingVerification', verifiedAt: null, notes: 'Second page is missing', history: [...verified.history, { fromStatus: 'Verified', toStatus: 'PendingVerification', changedByName: 'منى عادل', changedAt: '2026-12-24T10:00:00Z', reason: 'Edited after verification' }] },
      etag: '2',
    }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Edited after verification')).toBeInTheDocument();
    expect(screen.queryByText('Verified by')).not.toBeInTheDocument();
    expect(api.sent(`PATCH ${RX}`)[0]).toMatchObject({ body: { patientId: 'p1', prescriberId: 'd1', prescriptionDate: draft.prescriptionDate, notes: 'Second page is missing' } });
  });

  // US-08-03-AC5, US-08-04-AC7
  it('offers no edit after something was dispensed or when it is closed', async () => {
    for (const status of ['PartiallyDispensed', 'FullyDispensed', 'Cancelled', 'Expired'] as Status[]) {
      const { unmount } = open({ ...verified, status }, pharmacist);
      await screen.findByRole('heading', { name: draft.number });
      expect(screen.queryByRole('button', { name: /^(Edit|Remove|Add an item)/ }), status).not.toBeInTheDocument();
      unmount();
    }
  });

  it('reloads after somebody else changed it, and starts the edit again', async () => {
    open(draft, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit Amoxil · 500 mg' }));
    api.on(`PATCH ${RX}/items/i1`, ({ headers }) => (headers.get('If-Match') === '2' ? { body: amoxil, etag: '3' } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    server = { rx: { ...draft, items: [{ ...amoxil, prescribedQuantity: 5 }] }, etag: '2' };
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(dialog().getByLabelText('Quantity')).toHaveValue('5'));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent(`PATCH ${RX}/items/i1`).at(-1)!.body).toMatchObject({ medicineId: 'm1', freeTextMedicineName: null, prescribedQuantity: 5 });
  });

  // US-08-04-AC5
  it('takes an item off and keeps it visible', async () => {
    open({ ...draft, items: [amoxil, augmentin] }, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Augmentin 1g' }));
    api.on(`DELETE ${RX}/items/i2`, () => {
      server = { rx: { ...draft, removedItems: [augmentin] }, etag: '2' };
      return { body: augmentin, etag: '2' };
    });
    await userEvent.click(dialog().getByRole('button', { name: 'Remove' }));
    expect(await screen.findByText('Items taken off the prescription')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove Augmentin 1g' })).not.toBeInTheDocument();
  });

  // US-08-10-AC1, US-08-10-AC3
  it('cancels with a reason', async () => {
    open({ ...verified, status: 'PartiallyDispensed' }, pharmacist);
    await userEvent.click(await screen.findByRole('button', { name: 'Cancel the prescription' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'x');
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel the prescription' }));
    expect(await dialog().findByText('Give a reason of 5 to 500 characters.')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/cancel`)).toHaveLength(0);
    api.on(`POST ${RX}/cancel`, () => ({ body: { ...verified, status: 'Cancelled' }, etag: '2' }));
    await userEvent.type(dialog().getByLabelText('Reason'), ' Doctor changed therapy');
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel the prescription' }));
    expect(await screen.findByText('The prescription was cancelled.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel the prescription' })).not.toBeInTheDocument();
    expect(api.sent(`POST ${RX}/cancel`)[0]).toMatchObject({ body: { reason: 'x Doctor changed therapy' } });
  });

  // US-08-09-AC3, US-08-11-AC1
  it('shows the history oldest first, with the system as the one who expired it', async () => {
    open({ ...draft, status: 'Expired', history: [...draft.history, { fromStatus: 'Draft', toStatus: 'Expired', changedByName: null, changedAt: '2027-01-25T00:00:00Z', reason: 'Validity ended' }] }, manager, PAGE, 'ar');
    const rows = within(await screen.findByRole('table', { name: 'سجل الحالة' })).getAllByRole('row');
    expect(rows[1]).toHaveTextContent('منى عادل');
    expect(rows[2]).toHaveTextContent('النظام');
    expect(rows[2]).toHaveTextContent('انتهت مدة الصلاحية');
  });
});

describe('substitution', () => {
  const substitute: Substitution = {
    id: 'u1', substituteMedicineId: 'm2', medicineNameEn: 'Augmentin', medicineNameAr: null, strengthText: '1 g', prescriptionClass: 'PrescriptionOnly', itemQuantityBaseUnits: 40, substituteQuantityBaseUnits: 20, dispensedQuantityBaseUnits: 5,
    reason: 'OutOfStock', reasonText: null, isCatalogAlternative: false, approvedByName: 'سارة عادل', approvedAt: '2026-12-24T09:30:00Z', isActive: true,
  };
  const allow = () => {
    api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'AllowGenericSubstitution', value: true, isDefault: false }] } }));
    api.on('GET /catalog/medicines/m1/alternatives', () => ({ body: { items: [{ medicine: { id: 'm9' } }] } }));
  };

  // US-08-16-AC1, US-08-16-AC3, US-08-16-AC4, US-08-16-AC7, TS-08-097
  it('warns about a medicine the catalog does not list, and needs quantity, reason and consent', async () => {
    allow();
    open(verified, pharmacist);
    await userEvent.click(await screen.findByRole('button', { name: 'Give another medicine instead of Amoxil · 500 mg' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve the substitute' }));
    expect(await dialog().findByText('Confirm that the patient agreed to the other medicine.')).toBeInTheDocument();
    expect(dialog().getByRole('combobox', { name: 'Other medicine' })).toHaveAccessibleDescription('This field is required.');
    await pick(dialog(), 'Other medicine', 'aug', /Augmentin/);
    expect(await dialog().findByText('Not a catalog-listed alternative — pharmacist decision.')).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Units of the other medicine'), '20');
    await userEvent.selectOptions(dialog().getByLabelText('Reason'), 'Other reason');
    await userEvent.click(dialog().getByLabelText('The patient agreed to the other medicine'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve the substitute' }));
    expect(dialog().getByLabelText('Explanation')).toHaveAccessibleDescription('Explain the reason in 5 to 500 characters.');
    expect(api.sent(`POST ${RX}/items/i1/substitutions`)).toHaveLength(0);

    await userEvent.type(dialog().getByLabelText('Explanation'), 'Doctor agreed by phone');
    api.on(`POST ${RX}/items/i1/substitutions`, () => {
      server = { rx: { ...verified, items: [{ ...amoxil, substitutions: [substitute] }] }, etag: '2' };
      return { status: 201, body: substitute, etag: '2' };
    });
    await userEvent.click(dialog().getByRole('button', { name: 'Approve the substitute' }));
    expect(await screen.findByText('5 of 20 units given')).toBeInTheDocument();
    const [sent] = api.sent(`POST ${RX}/items/i1/substitutions`);
    expect(sent.headers.get('If-Match')).toBe('1');
    expect(sent.body).toEqual({ substituteMedicineId: 'm2', substituteQuantityBaseUnits: 20, reason: 'Other', reasonText: 'Doctor agreed by phone', patientConsentObtained: true });
  });

  // US-08-16-AC5, US-08-16-AC6
  it('is offered only when it is allowed, to who verifies, while something remains', async () => {
    const cases: [boolean, Prescription, string[]][] = [[false, verified, pharmacist], [true, verified, cashier], [true, draft, pharmacist], [true, { ...verified, items: [{ ...amoxil, availableQuantityBaseUnits: 0 }] }, pharmacist]];
    for (const [on, rx, permissions] of cases) {
      api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'AllowGenericSubstitution', value: on, isDefault: false }] } }));
      const { unmount } = open(rx, permissions);
      await screen.findByRole('heading', { name: draft.number });
      expect(screen.queryByRole('button', { name: /^Give another medicine/ })).not.toBeInTheDocument();
      unmount();
    }
  });

  // US-08-16-AC2
  it('names both medicines where a substitute was dispensed', async () => {
    const record = { id: 'd1', prescriptionItemId: 'i1', substitutionId: 'u1', saleId: 's1', saleNumber: 'CAI01-INV-2026-000001', batchNumber: 'B1', expiryDate: '2028-01-31', quantityBaseUnits: 5, fillNumber: 0, pharmacistName: 'سارة عادل', dispensedAt: '2026-12-24T10:00:00Z', reversesDispensingRecordId: null, returnNumbers: [] };
    open({ ...verified, status: 'PartiallyDispensed', items: [{ ...amoxil, substitutions: [substitute] }], dispensingRecords: [record] }, manager, PAGE, 'ar');
    const row = within(await screen.findByRole('table', { name: 'ما تم صرفه' })).getAllByRole('row')[1];
    expect(row).toHaveTextContent('Augmentin · 1 g');
    expect(row).toHaveTextContent('بدلًا من Amoxil · 500 mg');
  });
});

describe('refills', () => {
  const dispensed: Prescription = {
    ...verified, status: 'FullyDispensed', refillsAllowed: 2, items: [{ ...amoxil, dispensedQuantityBaseUnits: 40, remainingQuantityBaseUnits: 0 }],
    dispensingRecords: [{ id: 'd1', prescriptionItemId: 'i1', substitutionId: null, saleId: 's1', saleNumber: 'CAI01-INV-2026-000001', batchNumber: 'B1', expiryDate: '2028-01-31', quantityBaseUnits: 40, fillNumber: 0, pharmacistName: 'سارة عادل', dispensedAt: '2026-12-24T10:00:00Z', reversesDispensingRecordId: null, returnNumbers: [] }],
  };
  const allow = (value: boolean) => api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'AllowPrescriptionRefills', value, isDefault: false }] } }));

  // US-08-19-AC1
  it('starts a refill of a completely dispensed prescription and names the fills', async () => {
    allow(true);
    open(dispensed, pharmacist);
    expect(await screen.findByText('0 used of 2')).toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: 'Start a refill' }));
    api.on(`POST ${RX}/refills`, () => ({ body: { ...dispensed, status: 'Verified', refillsUsed: 1, items: [amoxil], history: [...dispensed.history, { fromStatus: 'FullyDispensed', toStatus: 'Verified', changedByName: 'سارة عادل', changedAt: '2026-12-24T11:00:00Z', reason: 'Refill 1' }] }, etag: '2' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Start a refill' }));
    expect(await screen.findByText(/^The refill was started/)).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/refills`)[0].headers.get('If-Match')).toBe('1');
    expect(screen.getByText('Refill 1 started')).toBeInTheDocument();
    expect(within(screen.getByRole('table', { name: 'Dispensed' })).getByText('First')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Start a refill' })).not.toBeInTheDocument();
  });

  // US-08-19-AC2, US-08-19-AC3
  it('offers no refill when it is turned off, used up or not allowed for the user', async () => {
    for (const [on, rx, permissions] of [[false, dispensed, pharmacist], [true, { ...dispensed, refillsUsed: 2 }, pharmacist], [true, { ...dispensed, status: 'PartiallyDispensed' as Status }, pharmacist], [true, dispensed, cashier]] as const) {
      allow(on);
      const { unmount } = open(rx, [...permissions]);
      await screen.findByRole('heading', { name: draft.number });
      await waitFor(() => expect(api.sent('GET /settings/organization').length).toBeGreaterThan(0));
      expect(screen.queryByRole('button', { name: 'Start a refill' })).not.toBeInTheDocument();
      unmount();
    }
  });

  // FR-08-045
  it('registers the number of refills only while they are allowed', async () => {
    allow(true);
    open(draft, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Edit the details' }));
    const refills = await dialog().findByLabelText('Refills written on the prescription');
    await userEvent.clear(refills);
    await userEvent.type(refills, '12');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(refills).toHaveAccessibleDescription(/outside the allowed limits/);
    expect(refills).toBeInvalid();
    expect(api.sent(`PATCH ${RX}`)).toHaveLength(0);
    await userEvent.clear(refills);
    await userEvent.type(refills, '3');
    api.on(`PATCH ${RX}`, () => ({ body: { ...draft, refillsAllowed: 3 }, etag: '2' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('0 used of 3')).toBeInTheDocument();
    expect(api.sent(`PATCH ${RX}`)[0].body).toMatchObject({ refillsAllowed: 3 });
  });
});

describe('attachments', () => {
  const jpeg = (size = 10) => new File([new Uint8Array(size)], 'rx.jpg', { type: 'image/jpeg' });

  // US-08-05-AC1
  it('uploads a photo and says calmly that it was not scanned', async () => {
    open(draft, cashier);
    const camera = await screen.findByLabelText('Take a photo');
    expect(camera).toHaveAttribute('capture', 'environment');
    api.on(`POST ${RX}/attachments`, () => {
      server = { rx: { ...draft, attachments: [photo] }, etag: '2' };
      return { status: 201, body: photo };
    });
    await userEvent.upload(camera, jpeg());
    expect(await screen.findByText('Not checked')).toBeInTheDocument();
    expect(screen.getByText(/does not check files for malware yet/)).toBeInTheDocument();
    expect(screen.getByText('3 MB')).toBeInTheDocument();
    const [sent] = api.sent(`POST ${RX}/attachments`);
    expect((sent.body as FormData).get('file')).toBeInstanceOf(File);
    expect(sent.headers.get('Authorization')).toBe('Bearer t');
    expect(screen.queryByRole('progressbar')).not.toBeInTheDocument();
    expect(api.sent(`GET ${RX}/attachments/a1/content`)).toHaveLength(0);
  });

  // US-08-05-AC4, US-08-05-AC5
  it('refuses what the settings do not allow, and shows what the server refuses', async () => {
    api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'PrescriptionAttachmentMaxSizeMb', value: 1 }, { key: 'PrescriptionAttachmentMaxCount', value: 2 }] } }));
    open({ ...draft, attachments: [photo] }, cashier);
    await screen.findByText(/Largest size in MB: 1. Most files: 2./);
    const choose = screen.getByLabelText('Choose a file');
    await userEvent.upload(choose, jpeg(1024 * 1024 + 1));
    expect(await screen.findByText('The file is larger than allowed.')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/attachments`)).toHaveLength(0);
    api.on(`POST ${RX}/attachments`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.ATTACHMENT_LIMIT_REACHED' } }));
    await userEvent.upload(choose, jpeg());
    expect(await screen.findByText('The prescription has the most pictures it can have.')).toBeInTheDocument();
    fireEvent.change(choose, { target: { files: [new File(['x'], 'notes.txt', { type: 'text/plain' })] } });
    expect(await screen.findByText('Only JPEG, PNG, HEIC and PDF files can be added.')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/attachments`)).toHaveLength(1);
  });

  it('offers no more files at the limit', async () => {
    api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'PrescriptionAttachmentMaxCount', value: 1 }] } }));
    open({ ...draft, attachments: [photo] }, cashier);
    expect(await screen.findByText('The prescription has the most pictures it can have: 1.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Choose a file')).not.toBeInTheDocument();
  });

  // US-08-05-AC6, US-08-05-AC7
  it('can remove a picture before the verification only, and add none to a cancelled prescription', async () => {
    const { unmount } = open({ ...draft, attachments: [photo] }, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Photo 1' }));
    api.on(`DELETE ${RX}/attachments/a1`, () => {
      server = { rx: draft, etag: '2' };
      return { status: 204 };
    });
    await userEvent.click(dialog().getByRole('button', { name: 'Remove' }));
    expect(await screen.findByText('No pictures.')).toBeInTheDocument();
    unmount();
    const second = open(verified, cashier);
    await screen.findByRole('button', { name: 'Show Photo 1' });
    expect(screen.queryByRole('button', { name: 'Remove Photo 1' })).not.toBeInTheDocument();
    expect(screen.getByLabelText('Choose a file')).toBeInTheDocument();
    second.unmount();
    open({ ...verified, status: 'Cancelled' }, cashier);
    await screen.findByRole('button', { name: 'Show Photo 1' });
    expect(screen.queryByLabelText('Choose a file')).not.toBeInTheDocument();
  });

  // US-08-06-AC1
  it('opens a picture with the access token, on request, and forgets it when closed', async () => {
    api.on(`GET ${RX}/attachments/a1/content`, () => ({ body: 'picture' }));
    open(verified, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Show Photo 1' }));
    expect(await dialog().findByRole('img', { name: `Picture of prescription ${draft.number}` })).toHaveAttribute('src', 'blob:picture');
    expect(api.sent(`GET ${RX}/attachments/a1/content`)).toHaveLength(1);
    expect(api.sent(`GET ${RX}/attachments/a1/content`)[0].headers.get('Authorization')).toBe('Bearer t');
    expect(URL.revokeObjectURL).not.toHaveBeenCalled();
    fireEvent.error(dialog().getByRole('img'));
    expect(dialog().getByRole('link', { name: 'Save the picture on this device' })).toHaveAttribute('download', `${draft.number}.jpeg`);
    await userEvent.click(dialog().getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:picture'));
  });

  // US-08-06-AC3
  it('does not offer a file that is not usable, and explains a refusal', async () => {
    api.on(`GET ${RX}/attachments/a1/content`, () => ({ status: 409, body: { code: 'PRESCRIPTIONS.ATTACHMENT_NOT_AVAILABLE' } }));
    open({ ...verified, attachments: [photo, { ...photo, attachmentId: 'a2', scanStatus: 'Infected' }, { ...photo, attachmentId: 'a3', scanStatus: 'Pending' }] }, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Show Photo 1' }));
    expect(await dialog().findByRole('alert')).toHaveTextContent('cannot be opened');
    expect(screen.queryByRole('button', { name: /Photo [23]/ })).not.toBeInTheDocument();
  });

  // US-08-05-AC2, US-08-05-AC3
  it('follows the malware check without reading the prescription again, and says what to do', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const waiting: Attachment = { ...photo, scanStatus: 'Pending' };
      let files = [waiting];
      api.on(`GET ${RX}/attachments`, () => ({ body: files }));
      open({ ...draft, attachments: [waiting] }, cashier);
      expect(await screen.findByText('Being checked')).toBeInTheDocument();
      expect(screen.getByText(/can be opened as soon as the check is done/)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Show Photo 1' })).not.toBeInTheDocument();
      await act(() => vi.advanceTimersByTimeAsync(10_500));
      expect(api.sent(`GET ${RX}/attachments`).length).toBeGreaterThan(1);
      expect(api.sent(`GET ${RX}`)).toHaveLength(1);

      files = [{ ...photo, scanStatus: 'Infected' }];
      server = { rx: { ...draft, attachments: files }, etag: '1' };
      await act(() => vi.advanceTimersByTimeAsync(10_500));
      expect(await screen.findByText('Harmful file')).toBeInTheDocument();
      expect(screen.getByText(/contained malware and was deleted/)).toBeInTheDocument();
      const asked = api.sent(`GET ${RX}/attachments`).length;
      await act(() => vi.advanceTimersByTimeAsync(30_000));
      expect(api.sent(`GET ${RX}/attachments`)).toHaveLength(asked);
      expect(api.sent(`GET ${RX}`)).toHaveLength(2);
    } finally {
      vi.useRealTimers();
    }
  });

  // SPEC-08 §13 case 12
  it('shows a failed check in Arabic', async () => {
    open({ ...draft, attachments: [{ ...photo, scanStatus: 'ScanFailed' }] }, cashier, PAGE, 'ar');
    expect(await screen.findByText('تعذّر الفحص')).toBeInTheDocument();
    expect(screen.getByText(/أضفه مرة أخرى/)).toBeInTheDocument();
  });
});

describe('verification', () => {
  const pending: Prescription = { ...draft, status: 'PendingVerification', attachments: [photo], items: [amoxil, augmentin] };
  const start = async (rx = pending) => {
    api.on(`GET ${RX}/attachments/a1/content`, () => ({ body: 'picture' }));
    open(rx, pharmacist, `${PAGE}/verify`);
    await screen.findByText('Confirm', { selector: 'h2' });
  };
  const tick = async (name: RegExp) => userEvent.click(screen.getByRole('checkbox', { name }));

  // US-08-08-AC1, US-08-08-AC2, US-08-08-AC3, US-08-08-AC4
  it('needs a medicine for every item and every confirmation', async () => {
    await start();
    expect(await screen.findByRole('img')).toBeInTheDocument();
    await tick(/checked Amoxil/);
    await tick(/date can be read/);
    await userEvent.click(button('Confirm the verification'));
    expect(screen.getByRole('alert')).toHaveTextContent('First choose the catalog medicine');

    api.on(`POST ${RX}/items/i2/resolve`, () => ({ body: { ...augmentin, medicineId: 'm2', medicineNameEn: 'Augmentin', strengthText: '1 g', isResolved: true }, etag: '2' }));
    await pick(screen, 'Medicine for Augmentin 1g', 'aug', /Augmentin · 1 g/);
    await userEvent.click(button('Use this medicine'));
    expect(await screen.findByText('Written as:')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/items/i2/resolve`)[0]).toMatchObject({ body: { medicineId: 'm2' } });
    expect(screen.getByRole('checkbox', { name: /checked Amoxil/ })).toBeChecked();

    await userEvent.click(button('Confirm the verification'));
    expect(screen.getByRole('alert')).toHaveTextContent('Confirm every point and every item first.');
    expect(screen.getByRole('checkbox', { name: /checked Augmentin/ })).toHaveAccessibleDescription('Not confirmed yet.');
    expect(screen.getByRole('checkbox', { name: /right person/ })).toHaveAccessibleDescription('Not confirmed yet.');
    expect(api.sent(`POST ${RX}/verify`)).toHaveLength(0);

    await tick(/checked Augmentin/);
    await tick(/right person/);
    await tick(/match the picture/);
    api.on(`POST ${RX}/verify`, () => ({ body: verified, etag: '3' }));
    await userEvent.click(button('Confirm the verification'));
    expect(await screen.findByText('The prescription is verified.')).toBeInTheDocument();
    const [sent] = api.sent(`POST ${RX}/verify`);
    expect(sent.headers.get('If-Match')).toBe('2');
    expect(sent.body).toEqual({
      checklistVersion: 1,
      checklist: { prescriberAndDateLegible: true, patientIdentityMatches: true, attachmentMatchesItems: true },
      itemAcknowledgements: [{ itemId: 'i1', verified: true }, { itemId: 'i2', verified: true }],
    });
    expect(api.sent(`GET ${RX}/attachments/a1/content`)).toHaveLength(1); // the picture was opened, and logged, once
  });

  it('asks to check everything again when somebody changed the prescription meanwhile', async () => {
    await start({ ...pending, items: [amoxil] });
    for (const name of [/checked Amoxil/, /date can be read/, /right person/, /match the picture/]) await tick(name);
    api.on(`POST ${RX}/verify`, () => ({ status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    await userEvent.click(button('Confirm the verification'));
    server = { rx: { ...pending, items: [{ ...amoxil, prescribedQuantity: 9 }] }, etag: '5' };
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    expect(await screen.findByText(/changed while you were checking/)).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: /checked Amoxil/ })).not.toBeChecked();
  });

  // US-08-08-AC5, US-08-08-AC6
  it('explains a missing picture and a missing patient', async () => {
    await start({ ...pending, items: [amoxil], attachments: [], patientId: null, patientName: null });
    expect(screen.getByText(/There is no picture/)).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /match the picture/ })).not.toBeInTheDocument();
    for (const name of [/checked Amoxil/, /date can be read/, /does not need a patient/]) await tick(name);
    api.on(`POST ${RX}/verify`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.ATTACHMENT_REQUIRED' } }));
    await userEvent.click(button('Confirm the verification'));
    expect(await screen.findByText(/^Add a picture of the prescription/)).toBeInTheDocument();
    api.on(`POST ${RX}/verify`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.PATIENT_REQUIRED' } }));
    await userEvent.click(button('Confirm the verification'));
    expect(await screen.findByText(/needs a patient/)).toBeInTheDocument();
  });

  // US-08-06-AC3, FR-08-020
  it('does not ask to compare with a picture that waits for its malware check', async () => {
    const waiting: Attachment = { ...photo, scanStatus: 'Pending' };
    api.on(`GET ${RX}/attachments`, () => ({ body: [waiting] }));
    await start({ ...pending, attachments: [waiting] });
    expect(screen.getByText(/being checked for malware/)).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /match the picture/ })).not.toBeInTheDocument();
    server.rx = pending;
    api.on(`GET ${RX}/attachments`, () => ({ body: [photo] }));
    expect(await screen.findByRole('checkbox', { name: /match the picture/ }, { timeout: 15_000 })).toBeInTheDocument();
  }, 20_000);

  // US-08-17-AC1, US-08-17-AC2, US-08-17-AC3, US-08-17-AC4
  it('is not possible before an allergy warning is acknowledged with a reason', async () => {
    const alert = { itemId: 'i1', medicineId: 'm1', alertKey: 'm1:a1', allergenDescription: 'Amoxicillin', allergenDescriptionAr: 'أموكسيسيلين', severity: 'Severe' as const, reaction: 'Rash', acknowledgement: null };
    alerts = { ...alerts, alerts: [alert] };
    await start({ ...pending, items: [amoxil], attachments: [] });
    expect(await screen.findByText(/^Decision support only. Information depends on recorded patient data/)).toBeInTheDocument();
    expect(screen.getByText('Amoxil · 500 mg', { selector: 'bdi.font-semibold' }).closest('p')).toHaveTextContent('Amoxil · 500 mg — Amoxicillin · Severe · Rash');
    for (const name of [/checked Amoxil/, /date can be read/, /right person/]) await tick(name);
    await userEvent.click(button('Confirm the verification'));
    expect(screen.getByText('First acknowledge the allergy warning.')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/verify`)).toHaveLength(0);

    await userEvent.click(button('Acknowledge the warning about Amoxil · 500 mg'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'ok');
    await userEvent.click(dialog().getByRole('button', { name: 'Acknowledge the warning' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    api.on(`POST ${RX}/alert-overrides`, ({ body }) => ({ status: 201, body: { ...alerts, alerts: [{ ...alert, acknowledgement: { reason: (body as { reason: string }).reason, by: 'سارة عادل', at: '2026-12-24T09:00:00Z' } }] } }));
    await userEvent.type(dialog().getByLabelText('Reason'), ', she took it before');
    await userEvent.click(dialog().getByRole('button', { name: 'Acknowledge the warning' }));
    expect(await screen.findByText('ok, she took it before')).toBeInTheDocument();
    expect(api.sent(`POST ${RX}/alert-overrides`)[0].body).toEqual({ alertType: 'Allergy', alertKey: 'm1:a1', itemId: 'i1', reason: 'ok, she took it before' });
    expect(api.sent(`GET ${RX}/alerts`)).toHaveLength(1); // reading is logged

    api.on(`POST ${RX}/verify`, () => ({ body: verified, etag: '3' }));
    await userEvent.click(button('Confirm the verification'));
    expect(await screen.findByText('The prescription is verified.')).toBeInTheDocument();
  });

  // US-08-17 error scenario and edge case
  it('says in Arabic when allergies were not checked', async () => {
    alerts = { ...alerts, status: 'Unavailable', mode: null };
    const { unmount } = open({ ...pending, items: [amoxil], attachments: [] }, pharmacist, `${PAGE}/verify`, 'ar');
    expect(await screen.findByText(/فحص الحساسية غير متاح/)).toBeInTheDocument();
    unmount();
    alerts = { ...alerts, status: 'NoPatient' };
    open({ ...pending, items: [amoxil], attachments: [], patientId: null, patientName: null }, pharmacist, `${PAGE}/verify`, 'ar');
    expect(await screen.findByText(/لا يوجد مريض مرتبط/)).toBeInTheDocument();
  });

  // US-08-08-AC7
  it('is not open to a cashier, and reads nothing', async () => {
    open(pending, cashier, `${PAGE}/verify`);
    expect(await screen.findByText(/permission/)).toBeInTheDocument();
    expect(api.sent(`GET ${RX}`)).toHaveLength(0);
  });
});

describe('prescribers', () => {
  // US-08-02-AC1, US-08-02-AC3
  it('adds a prescriber and mentions a possible duplicate', async () => {
    openAs('/prescribers', { permissions: owner });
    await screen.findByText('Dr. Ahmed Samir');
    await userEvent.click(button('Add a prescriber'));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/^Enter the prescriber's name/)).toBeInTheDocument();
    api.on('POST /prescribers', () => ({ status: 201, body: { ...samir, id: 'd2', warnings: ['PRESCRIPTIONS.POSSIBLE_DUPLICATE_PRESCRIBER'] } }));
    await userEvent.type(dialog().getByLabelText('Full name'), 'Dr. Ahmed Samir');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/there is another prescriber with the same name/)).toBeInTheDocument();
    expect(api.sent('POST /prescribers')[0].body).toEqual({ fullName: 'Dr. Ahmed Samir', specialty: '', clinicName: '', phone: '', licenseNumber: '' });
  });

  // US-08-02-AC2, US-08-02-AC4
  it('searches, and offers changes only to those who manage prescribers', async () => {
    const { unmount } = openAs('/prescribers', { permissions: cashier }, 'ar');
    await screen.findByText('Dr. Ahmed Samir');
    await userEvent.click(screen.getByLabelText('إظهار الموقوفين أيضًا'));
    await userEvent.type(screen.getByLabelText(/^بحث/), 'ahmed');
    await waitFor(() => expect(Object.fromEntries(api.sent('GET /prescribers').at(-1)!.url.searchParams)).toEqual({ q: 'ahmed', includeInactive: 'true' }));
    expect(screen.queryByRole('button', { name: /^تعديل|^إيقاف/ })).not.toBeInTheDocument();
    unmount();

    openAs('/prescribers', { permissions: owner });
    await userEvent.click(await screen.findByRole('button', { name: 'Deactivate Dr. Ahmed Samir' }));
    api.on('POST /prescribers/d1/deactivate', () => ({ body: { ...samir, isActive: false } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Deactivate' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent('POST /prescribers/d1/deactivate')[0].headers.get('If-Match')).toBe('7');
    await act(async () => {});
  });
});

describe('dispensing', () => {
  const record = { id: 'd1', prescriptionItemId: 'i1', substitutionId: null, saleId: 's1', saleNumber: 'CAI01-INV-2026-000001', batchNumber: 'B1', expiryDate: '2027-01-31', quantityBaseUnits: 20, fillNumber: 0, pharmacistName: 'سارة عادل', dispensedAt: '2026-12-24T10:00:00Z', reversesDispensingRecordId: null, returnNumbers: ['CAI01-RET-2026-000001'] };

  // US-08-09-AC2, US-08-14-AC1, AC3
  it('lists what was dispensed, returned and taken back', async () => {
    open({ ...verified, status: 'PartiallyDispensed', dispensingRecords: [record, { ...record, id: 'd2', fillNumber: 0, quantityBaseUnits: -20, reversesDispensingRecordId: 'd1' }] }, [...pharmacist, 'sales.sales.read']);
    const table = within(await screen.findByRole('table', { name: 'Dispensed' }));
    const [first, second] = table.getAllByRole('row').slice(1);
    expect(first).toHaveTextContent('B1 · 01/2027');
    expect(first).toHaveTextContent('Returned: CAI01-RET-2026-000001');
    expect(within(first).getByRole('link')).toHaveAttribute('href', '/b/b1/sales/s1');
    expect(second).toHaveTextContent('Sale voided');
  });

  // US-08-12-AC9
  it('starts at the point of sale, for users who may dispense', async () => {
    const { unmount } = open(verified, [...pharmacist, 'sales.pos.sell', 'prescriptions.dispense']);
    expect(await screen.findByRole('link', { name: 'Dispense' })).toHaveAttribute('href', '/b/b1/pos?prescription=rx1');
    unmount();
    open(verified, [...cashier, 'sales.pos.sell']);
    await screen.findByRole('heading', { name: verified.number });
    expect(screen.queryByRole('link', { name: 'Dispense' })).not.toBeInTheDocument();
  });

  // US-08-15-AC4
  it('shows and exports the register of controlled medicines', async () => {
    const REGISTER = '/branches/b1/controlled-register';
    const entry = { id: 'e1', entryNumber: 'CAI01-CMR-2026-000018', entryType: 'Reversal', occurredAt: '2026-12-24T10:00:00Z', medicineNameEn: 'Tramal', medicineNameAr: null, strengthText: '50 mg', batchNumber: 'B7', quantityBaseUnits: -10, balanceAfterBaseUnits: 40, patientName: 'هالة محمود', prescriberName: 'Dr. Ahmed Samir', prescriberLicense: '12345', prescriptionNumber: 'CAI01-RX-2026-000001', saleNumber: 'CAI01-INV-2026-000001', pharmacistName: 'سارة عادل' };
    api.on(`GET ${REGISTER}`, () => ({ body: { items: [entry], nextCursor: null } }));
    api.on(`POST ${REGISTER}/exports`, () => ({ body: 'csv' }));
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    openAs('/b/b1/controlled-register?from=2026-12-01&to=2026-12-24', { permissions: [...pharmacist, 'prescriptions.controlled-register.read'] });
    const row = await screen.findByRole('row', { name: /000018/ });
    expect(row).toHaveTextContent('Taken back');
    expect(row).toHaveTextContent('40');
    await userEvent.click(button('Save as a file (CSV)'));
    await waitFor(() => expect(click).toHaveBeenCalledOnce());
    expect(api.sent(`POST ${REGISTER}/exports`)[0].body).toEqual({ format: 'csv', from: '2026-12-01', to: '2026-12-24', medicineId: null, lang: 'en' });
    click.mockRestore();

    vi.stubGlobal('print', vi.fn());
    api.on(`POST ${REGISTER}/exports`, () => ({ body: { items: [entry] } }));
    await userEvent.click(button('Print'));
    const paper = await screen.findByRole('article', { name: 'Controlled medicines register', hidden: true });
    await waitFor(() => expect(print).toHaveBeenCalledOnce());
    for (const part of ['REG-02', 'CAI01-CMR-2026-000018', 'هالة محمود', 'Tramal']) expect(paper).toHaveTextContent(part);
    expect(api.sent(`POST ${REGISTER}/exports`)[1].body).toMatchObject({ format: 'pdf' });
  });
});
