import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { cartKey, forgetCarts, type PosMedicine } from '../../stores/cart';
import { api, openAs, stubApi } from '../../test/app';
import { prescriptionKey } from '../prescriptions/prescriptions';
import type { AllergyCheck, AllergyMatch } from './allergyCheck';
import { isRefusal } from './pos';
import { ApiError } from '../../api/client';

stubApi();

const cashier = ['sales.pos.sell', 'sales.sales.read', 'patients.profiles.read', 'patients.profiles.manage', 'sales.cash-sessions.open-close'];
const pharmacist = [...cashier, 'patients.medical.read', 'patients.allergy-alerts.acknowledge', 'prescriptions.dispense', 'prescriptions.controlled.dispense', 'prescriptions.prescriptions.read'];
const POS = '/branches/b1/pos';
const SALES = '/branches/b1/sales';
const CHECK = 'POST /branches/b1/patients/p1/allergy-checks';
const HASH = 'cd'.repeat(32);
const amoxil: PosMedicine = {
  id: 'm1', code: 'M1', tradeNameEn: 'Amoxil 500mg', tradeNameAr: 'أموكسيل', strengthText: '500 mg', dosageFormNameEn: 'Capsule', dosageFormNameAr: 'كبسولة', packSize: 10, allowSplitPack: true, baseUnitNameEn: 'capsule', baseUnitNameAr: 'كبسولة',
  packPrice: 50, baseUnitPrice: 5, taxRatePercent: 0, requiresPrescription: false, isControlled: false, sellableQuantity: 100, nearestExpiry: '2027-01-31',
};
const rxOnly: PosMedicine = { ...amoxil, id: 'm2', code: 'M2', tradeNameEn: 'Concor 5mg', tradeNameAr: null, requiresPrescription: true };
const match: AllergyMatch = { medicineId: 'm1', allergyId: 'a1', ingredientNameEn: 'Amoxicillin', ingredientNameAr: 'أموكسيسيلين', severity: 'Severe', reaction: 'Skin rash', detailRestricted: false };
const context = {
  prescriptionId: 'rx1', number: 'CAI01-RX-2026-000001', patientId: 'p1', patientName: 'Mona Adel', prescriberName: 'Dr. Ahmed', expiresOn: '2027-01-20', alerts: [], allergyCheck: 'Checked',
  items: [
    { itemId: 'i1', dosage: '1 capsule', frequency: 'Twice a day', instructions: null, remainingQuantityBaseUnits: 30, availableQuantityBaseUnits: 30, approvedSubstitutes: [], medicine: rxOnly, suggested: { unit: 'Pack', quantity: 2, needsRounding: false } },
    { itemId: 'i2', dosage: null, frequency: null, instructions: null, remainingQuantityBaseUnits: 6, availableQuantityBaseUnits: 6, approvedSubstitutes: [], medicine: { ...amoxil, id: 'm3', tradeNameEn: 'Strip 14', packSize: 14, allowSplitPack: false }, suggested: { unit: 'Pack', quantity: 1, needsRounding: true } },
    { itemId: 'i3', dosage: null, frequency: null, instructions: null, remainingQuantityBaseUnits: 5, availableQuantityBaseUnits: 5, approvedSubstitutes: [], medicine: { ...amoxil, id: 'm4', tradeNameEn: 'Not there', sellableQuantity: 0 }, suggested: null },
  ],
};

type Line = { medicineId: string; quantity: number; prescriptionItemId?: string; roundingReason?: string | null };
type SaleBody = { patientId: string | null; allergyAcknowledgements: unknown[]; allergyOverrideId: string | null; lines: Line[]; expectedTotal: number };
let check: AllergyCheck;

beforeEach(() => {
  localStorage.removeItem(cartKey('u1', 'b1'));
  forgetCarts();
  vi.stubGlobal('print', vi.fn());
  check = { patientId: 'p1', mode: 'Warn', allergyStatus: 'Unknown', matches: [], unmatchedFreeTextAllergyCount: 0, medicinesWithoutIngredients: [], canAcknowledge: true, requiredOverride: null, acknowledgedOnPrescription: [] };
  api.on('GET /branches/b1/cash-sessions/current', () => ({ body: { id: 'c1', userId: 'u1', userName: 'منى', status: 'Open', openedAt: '2026-12-24T08:00:00Z', openingBusinessDate: '2026-12-24', openingFloat: 0 } }));
  api.on('GET /branches/b1/settings', () => ({ body: { items: [{ key: 'EnforcePrescriptionForRxOnly', value: true }] } }));
  api.on(`GET ${POS}/medicines/search`, ({ url }) => ({ body: { items: url.searchParams.get('q')!.startsWith('con') ? [rxOnly] : [amoxil] } }));
  api.on(`POST ${POS}/quote`, ({ body }) => {
    const lines = (body as SaleBody).lines;
    const total = 50 * lines.reduce((sum, l) => sum + l.quantity, 0);
    return {
      body: {
        pricesIncludeTax: false, grossAmount: total, lineDiscountTotal: 0, invoiceDiscountAmount: 0, netAmount: total, taxAmount: 0, totalAmount: total, discountPercent: 0, discountLimitPercent: 5, requiredOverride: null, shortages: [],
        warnings: lines.some((l) => l.medicineId === 'm2' && !l.prescriptionItemId) ? ['SALES.PRESCRIPTION_REQUIRED'] : [],
        lines: lines.map((l, i) => ({ cartLine: i, unit: 'Pack', quantity: l.quantity, unitPrice: 50, grossAmount: 0, lineDiscountAmount: 0, totalAmount: 50 * l.quantity })),
      },
    };
  });
  api.on('GET /patients', () => ({ body: { items: [{ id: 'p1', patientCode: 'PAT-000001', fullName: 'Mona Adel', maskedPhone: '•••5678', ageYears: 40, status: 'Active' }], page: 1, pageSize: 20, totalCount: 1 } }));
  api.on(CHECK, ({ body }) => {
    const { acknowledgements } = body as { acknowledgements: unknown[] };
    const needsApproval = !check.canAcknowledge && check.matches.length > 0 && acknowledgements.length === check.matches.length;
    return { body: { ...check, requiredOverride: needsApproval ? { permission: 'patients.allergy-alerts.acknowledge', contextType: 'AllergyAcknowledgement', contextHash: HASH } : null } };
  });
  api.on('GET /branches/b1/prescriptions', () => ({
    body: {
      items: [{ id: 'rx1', branchId: 'b1', number: context.number, prescriptionDate: '2026-12-21', status: 'Verified', patientId: 'p1', patientName: 'Mona Adel', prescriberName: 'Dr. Ahmed', itemCount: 3, remainingItemCount: 3 },
        { id: 'rx2', branchId: 'b1', number: 'CAI01-RX-2026-000002', prescriptionDate: '2026-12-22', status: 'Draft', patientId: 'p1', patientName: 'Mona Adel', prescriberName: 'Dr. Ahmed', itemCount: 1, remainingItemCount: 1 }],
      page: 1, pageSize: 50, totalCount: 2,
    },
  }));
  api.on('GET /branches/b1/prescriptions/rx1/dispensing-context', () => ({ body: context }));
  api.on(`POST ${SALES}`, ({ body }) => ({ status: 201, body: { id: 's1', invoiceNumber: 'CAI01-INV-2026-000001', totalAmount: (body as SaleBody).expectedTotal, changeAmount: 0, lines: (body as SaleBody).lines.map((l) => ({ prescription: l.prescriptionItemId ? { itemId: l.prescriptionItemId } : null })) } }));
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const sale = () => api.sent(`POST ${SALES}`)[0].body as SaleBody;
const open = async (permissions: string[], path = '/b/b1/pos') => {
  openAs(path, { permissions });
  await screen.findByRole('combobox', { name: 'Scan or search a medicine' });
};
const add = async (text: string, name: RegExp) => {
  await userEvent.type(screen.getByRole('combobox', { name: 'Scan or search a medicine' }), text);
  await userEvent.click(await screen.findByRole('option', { name }));
};
const linkPatient = async () => {
  await userEvent.type(screen.getByRole('combobox', { name: 'Link a patient (optional)' }), 'mona');
  await userEvent.click(await screen.findByRole('option', { name: /Mona Adel/ }));
};
const payable = () => waitFor(() => expect(button('Payment (F9)')).toBeEnabled());
/** Tests type as fast as a scanner, whose Enter does not pay; a person needs longer before Enter. */
const typeCash = async (amount: string) => {
  await userEvent.type(dialog().getByLabelText('Cash from the customer (EGP)'), amount);
  await act(() => new Promise((resolve) => setTimeout(resolve, 60)));
  await userEvent.keyboard('{Enter}');
};
const pay = async (amount: string) => {
  await payable();
  await userEvent.click(button('Payment (F9)'));
  await typeCash(amount);
  await screen.findByText('Sale recorded.');
};

describe('patient of the sale', () => {
  // US-07-06-AC1, US-06-25-AC1, TS-07-040, TS-06-149
  it('finds a patient, sells to them and starts the next sale without them', async () => {
    await open(cashier);
    await add('amo', /Amoxil/);
    await linkPatient();
    expect(within(screen.getByRole('region', { name: 'Patient' })).getByText('Mona Adel')).toBeInTheDocument();
    await pay('50');
    expect(sale()).toMatchObject({ patientId: 'p1', allergyAcknowledgements: [], allergyOverrideId: null });
    expect(screen.getByRole('combobox', { name: 'Link a patient (optional)' })).toBeInTheDocument();
  });

  // US-07-06-AC2, US-06-25-AC2, TS-07-041
  it('creates a patient with name and phone and links them without leaving the page', async () => {
    api.on('POST /patients', () => ({ status: 201, body: { id: 'p1', patientCode: 'PAT-000009', fullName: 'Mona Adel' } }));
    await open(cashier);
    await userEvent.click(button('New patient'));
    await userEvent.type(dialog().getByLabelText('Full name'), 'Mona Adel');
    await userEvent.type(dialog().getByLabelText('Mobile number'), '01112223334');
    await userEvent.click(dialog().getByRole('button', { name: 'Add the patient' }));
    expect(await screen.findByText('Mona Adel')).toBeInTheDocument();
    expect(api.sent('POST /patients')[0].body).toEqual({ fullName: 'Mona Adel', mobilePhone: '01112223334' });
    await userEvent.click(button('Remove the patient'));
    expect(screen.queryByText('Mona Adel')).not.toBeInTheDocument();
  });

  // US-07-14-AC1: at the counter the patient who exists is one click away
  it('links the patient who is registered already instead of a second one', async () => {
    api.on('POST /patients', () => ({ status: 409, body: { code: 'PATIENTS.POSSIBLE_DUPLICATE', candidates: [{ id: 'p1', patientCode: 'PAT-000001', fullName: 'Mona Adel', maskedPhone: '•••5678', ageYears: null, status: 'Active' }, { id: 'p8', patientCode: 'PAT-000008', fullName: 'Mona Old', maskedPhone: '•••5678', ageYears: null, status: 'Inactive' }] } }));
    await open(cashier);
    await userEvent.click(button('New patient'));
    await userEvent.type(dialog().getByLabelText('Full name'), 'Mona');
    await userEvent.type(dialog().getByLabelText('Mobile number'), '01012345678');
    await act(() => new Promise((resolve) => setTimeout(resolve, 60))); // slower than a scanner
    await userEvent.keyboard('{Enter}');
    await dialog().findByText('Mona Adel');
    await userEvent.type(dialog().getByLabelText('Mobile number'), '{Enter}');
    await waitFor(() => expect(api.sent('POST /patients')).toHaveLength(2));
    expect(api.sent('POST /patients')[1].body).not.toHaveProperty('confirmNotDuplicate');
    expect(await dialog().findByText(/This file is inactive/)).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Use this patient' })); // only one of the two
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Patient' })).getByText('Mona Adel')).toBeInTheDocument();
  });

  // US-07-15-AC2: the file was merged while the cart was open
  it('continues with the patient who remains, whose alerts are acknowledged again', async () => {
    api.on('GET /patients/p2', () => ({ body: { id: 'p2', patientCode: 'PAT-000002', fullName: 'Mona Remaining' } }));
    await open(cashier);
    await add('amo', /Amoxil/);
    const remains = { ...check, patientId: 'p2', matches: [match] };
    api.on(CHECK, () => ({ body: remains }));
    api.on('POST /branches/b1/patients/p2/allergy-checks', () => ({ body: remains }));
    await linkPatient();
    const panel = () => within(screen.getByRole('region', { name: 'Patient' }));
    expect(await panel().findByText('Mona Remaining')).toBeInTheDocument();
    expect(panel().getByRole('status')).toHaveTextContent('merged into another file');
    expect(await screen.findByText('Allergy warning')).toBeInTheDocument();
    await waitFor(() => expect(api.sent('POST /branches/b1/patients/p2/allergy-checks')).toHaveLength(1));
  });

  // US-07-06-AC5, US-06-25-AC2: selling needs neither the patient nor the permission
  it('shows no quick creation without the permission', async () => {
    await open(cashier.filter((p) => p !== 'patients.profiles.manage'));
    expect(screen.queryByRole('button', { name: 'New patient' })).not.toBeInTheDocument();
    await add('amo', /Amoxil/);
    await pay('50');
    expect(sale().patientId).toBeNull();
    expect(api.sent(CHECK)).toHaveLength(0);
  });
});

describe('approved substitute', () => {
  // US-08-16-AC2
  it('is put in the cart instead of the prescribed medicine, unless the pharmacist wants that one', async () => {
    const [first] = context.items;
    const substitute = { substitutionId: 'u1', medicineId: 'm1', availableQuantityBaseUnits: 20, medicine: amoxil, suggested: { unit: 'Pack', quantity: 2, needsRounding: false } };
    api.on('GET /branches/b1/prescriptions/rx1/dispensing-context', () => ({ body: { ...context, items: [{ ...first, approvedSubstitutes: [substitute] }] } }));
    await open(pharmacist, '/b/b1/pos?prescription=rx1');
    expect(await dialog().findByText('Approved substitute')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Add to the cart' }));
    expect(await screen.findByRole('group', { name: /Amoxil/ })).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: /Concor/ })).not.toBeInTheDocument();
    await pay('100');
    expect(sale().lines).toEqual([expect.objectContaining({ medicineId: 'm1', quantity: 2, prescriptionItemId: 'i1' })]);
    expect(screen.getByRole('link', { name: 'Dose labels' })).toHaveAttribute('href', '/b/b1/sales/s1/labels');

    await userEvent.click(button('Dispense a prescription'));
    await userEvent.type(dialog().getByLabelText('Prescription number'), context.number);
    await userEvent.click(dialog().getByRole('button', { name: 'Find' }));
    await userEvent.click(await dialog().findByRole('button', { name: context.number }));
    await userEvent.click(await dialog().findByLabelText('Give the prescribed medicine instead'));
    await userEvent.click(dialog().getByRole('button', { name: 'Add to the cart' }));
    expect(await screen.findByRole('group', { name: /Concor/ })).toBeInTheDocument();
  });
});

describe('allergy alert', () => {
  // US-08-17-AC1, US-08-17-AC3
  it('does not ask again for an alert that was acknowledged on the prescription', async () => {
    const alert = { type: 'Allergy', itemId: 'i1', medicineId: 'm2', alertKey: 'm2:a1', allergenDescription: 'Bisoprolol', allergenDescriptionAr: null, severity: 'Severe', reaction: null, acknowledgement: { reason: 'Confirmed with patient', by: 'Sara Adel', at: '2026-12-24T09:00:00Z' } };
    api.on('GET /branches/b1/prescriptions/rx1/dispensing-context', () => ({ body: { ...context, alerts: [alert] } }));
    check.matches = [{ ...match, medicineId: 'm2' }];
    check.acknowledgedOnPrescription = [{ medicineId: 'm2', allergyId: 'a1', by: 'Sara Adel' }];
    await open(pharmacist, '/b/b1/pos?prescription=rx1');
    expect(await dialog().findByRole('alert')).toHaveTextContent('Concor 5mg — Bisoprolol · SevereAcknowledged by Sara Adel: Confirmed with patient');
    await userEvent.click(dialog().getByRole('button', { name: 'Add to the cart' }));
    await userEvent.click(button('Remove Strip 14'));
    expect(await screen.findByText('Sara Adel acknowledged this on the prescription.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Acknowledge the warning' })).not.toBeInTheDocument();
    expect(api.sent(CHECK).at(-1)!.body).toMatchObject({ medicineIds: ['m2'], prescriptionItemIds: ['i1'] });
    await pay('100');
    expect(sale().allergyAcknowledgements).toEqual([]);
  });

  // US-07-07-AC5, AC7, US-06-25-AC3
  it('blocks the payment until the pharmacist gives a reason', async () => {
    check.matches = [match];
    await open(pharmacist);
    await add('amo', /Amoxil/);
    await linkPatient();
    const alert = (await screen.findByRole('heading', { name: 'Allergy warning' })).closest('[role=alert]')!;
    expect(alert).toHaveTextContent('Amoxil 500mg — Amoxicillin · Severe · Skin rash');
    expect(alert).toHaveTextContent('Decision support only');
    expect(button('Payment (F9)')).toBeDisabled();
    await userEvent.click(button('Acknowledge the warning'));
    await userEvent.selectOptions(dialog().getByLabelText('Reason'), 'Other');
    await userEvent.click(dialog().getByRole('button', { name: 'Confirm' }));
    expect(dialog().getByText(/For another reason, explain it/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Explanation'), 'Took it last month');
    await userEvent.click(dialog().getByRole('button', { name: 'Confirm' }));
    await pay('50');
    expect(sale().allergyAcknowledgements).toEqual([{ medicineId: 'm1', allergyId: 'a1', reasonCode: 'Other', reasonText: 'Took it last month' }]);
    expect(api.sent(CHECK)).toHaveLength(1); // every check is written to the access log
  });

  // US-07-07-AC4, AC6, BR-07-011
  it('lets a pharmacist approve for a cashier, who sees no medical detail', async () => {
    check.matches = [{ ...match, severity: null, reaction: null, detailRestricted: true }];
    check.canAcknowledge = false;
    api.on('POST /branches/b1/auth/override', () => ({ body: { managerOverrideId: 'o1', expiresAt: new Date(Date.now() + 120_000).toISOString(), overridingUser: { fullName: 'Dr. Sara' } } }));
    await open(cashier);
    await add('amo', /Amoxil/);
    await linkPatient();
    expect(await screen.findByText(/details only for a pharmacist/)).toBeInTheDocument();
    await userEvent.click(button('Acknowledge the warning'));
    await userEvent.selectOptions(dialog().getByLabelText('Reason'), 'PrescriberConfirmed');
    await userEvent.click(dialog().getByRole('button', { name: 'Confirm' }));
    await userEvent.click(await screen.findByRole('button', { name: "Pharmacist's approval" }));
    expect(button('Payment (F9)')).toBeDisabled();
    await userEvent.type(dialog().getByLabelText("Approver's e-mail"), 'sara@example.eg');
    await userEvent.type(dialog().getByLabelText("Approver's password"), 'secret-1');
    await userEvent.click(dialog().getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText('Dr. Sara approved this.')).toBeInTheDocument();
    expect(api.sent('POST /branches/b1/auth/override')[0].body).toEqual({ overriderEmail: 'sara@example.eg', password: 'secret-1', permission: 'patients.allergy-alerts.acknowledge', contextType: 'AllergyAcknowledgement', contextHash: HASH });
    await pay('50');
    expect(sale()).toMatchObject({ allergyOverrideId: 'o1', allergyAcknowledgements: [{ reasonCode: 'PrescriberConfirmed', reasonText: null }] });
  });

  // US-07-07-AC8
  it('offers no acknowledgement in block mode', async () => {
    check = { ...check, mode: 'Block', matches: [match] };
    await open(pharmacist);
    await add('amo', /Amoxil/);
    await linkPatient();
    expect(await screen.findByText(/cannot be sold to this patient/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Acknowledge the warning' })).not.toBeInTheDocument();
    expect(button('Payment (F9)')).toBeDisabled();
  });

  // SPEC-07 §13 edge case 13: fail closed, with the way out of selling without the patient
  it('does not sell to the patient while the check fails', async () => {
    api.on(CHECK, () => ({ status: 503, body: { code: 'PATIENTS.ACCESS_LOG_UNAVAILABLE' } }));
    await open(pharmacist);
    await add('amo', /Amoxil/);
    await linkPatient();
    expect(await screen.findByText(/The allergy check is not available/)).toBeInTheDocument();
    expect(button('Payment (F9)')).toBeDisabled();
    await userEvent.click(button('Remove the patient'));
    await payable();
    expect(isRefusal(new ApiError(503, 'PATIENTS.ACCESS_LOG_UNAVAILABLE', ''), false)).toBe(true); // such a sale was surely not recorded
  });

  // US-07-07-AC3 and edge case: no ingredient data
  it('says what it did not check', async () => {
    check = { ...check, unmatchedFreeTextAllergyCount: 1, medicinesWithoutIngredients: ['m1'] };
    await open(pharmacist);
    await add('amo', /Amoxil/);
    await linkPatient();
    expect(await screen.findByText(/1 allergy of the patient is written as text/)).toBeInTheDocument();
    expect(screen.getByText(/No ingredient data, so not checked/)).toHaveTextContent('Amoxil 500mg');
    await payable();
  });

  // Not for every patient: cosmetics have no ingredients, and a warning on each of them would soon be ignored.
  it('warns clearly about an unchecked medicine when the patient has allergies', async () => {
    check = { ...check, allergyStatus: 'HasAllergies', medicinesWithoutIngredients: ['m1'] };
    await open(pharmacist);
    await add('amo', /Amoxil/);
    await linkPatient();
    const text = await screen.findByText(/No ingredient data, so not checked/);
    expect(text.closest('[role="alert"], [role="status"]')).toHaveTextContent('This patient has allergies.');
    await payable();
  });

  // US-07-07-AC9: the server found an allergy that the POS did not know
  it('checks again when the sale is refused because of an allergy', async () => {
    api.on(`POST ${SALES}`, () => {
      check.matches = [match];
      return { status: 422, body: { code: 'PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED', matches: [match] } };
    });
    await open(pharmacist);
    await add('amo', /Amoxil/);
    await linkPatient();
    await payable();
    await userEvent.click(button('Payment (F9)'));
    await typeCash('50');
    expect(await screen.findByRole('heading', { name: 'Allergy warning' })).toBeInTheDocument();
    expect(button('Payment (F9)')).toBeDisabled();
  });
});

describe('prescription', () => {
  // US-08-13-AC7, TS-08-080
  it('marks a medicine that needs a prescription and keeps the payment closed', async () => {
    await open(cashier);
    await add('con', /Concor/);
    expect(within(screen.getByRole('group', { name: /Concor/ })).getByText('Prescription required')).toBeInTheDocument();
    expect(button('Payment (F9)')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Dispense a prescription' })).not.toBeInTheDocument();
  });

  // US-06-26-AC1, US-06-27-AC3, US-08-12-AC7
  it('loads what remains, limits the quantity and asks before a pack is rounded up', async () => {
    await open(pharmacist);
    await userEvent.click(button('Dispense a prescription'));
    await userEvent.type(dialog().getByLabelText('Prescription number'), 'cai01-rx-2026-000001');
    await userEvent.click(dialog().getByRole('button', { name: 'Find' }));
    expect(dialog().queryByText('CAI01-RX-2026-000002')).not.toBeInTheDocument();
    await userEvent.click(await dialog().findByRole('button', { name: context.number }));
    expect(api.sent('GET /branches/b1/prescriptions')[0].url.searchParams.get('number')).toBe(context.number);
    await userEvent.click(await dialog().findByRole('button', { name: 'Add to the cart' }));

    expect(screen.getAllByRole('group')).toHaveLength(2); // the third item is not in stock
    expect(screen.getByText('The patient of the prescription in the cart.')).toBeInTheDocument();
    expect(screen.queryByText('Prescription required')).not.toBeInTheDocument();
    const quantity = screen.getByRole('textbox', { name: 'Quantity of Concor 5mg' });
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '4');
    expect(quantity).toHaveValue('3');
    expect(screen.getByText(/Only 30 units remain of the prescription/)).toBeInTheDocument();
    expect(button('Payment (F9)')).toBeDisabled();
    await userEvent.click(screen.getByRole('checkbox', { name: 'Give the whole pack: 8 units more than remain' }));
    await pay('200');
    expect(sale()).toMatchObject({ patientId: 'p1', lines: [{ medicineId: 'm2', quantity: 3, prescriptionItemId: 'i1', roundingReason: null }, { medicineId: 'm3', quantity: 1, prescriptionItemId: 'i2', roundingReason: 'PackRounding' }] });
  });

  // US-06-26-AC5
  it('says in the line why the server refused its prescription', async () => {
    api.on(`POST ${SALES}`, () => ({ status: 422, body: { code: 'SALES.PRESCRIPTION_NOT_DISPENSABLE', errors: { 'lines[0].prescriptionItemId': ['PRESCRIPTIONS.EXPIRED'] } } }));
    await open(pharmacist, '/b/b1/pos?prescription=rx1');
    await userEvent.click(await dialog().findByRole('button', { name: 'Add to the cart' }));
    await userEvent.click(screen.getByRole('button', { name: 'Remove Strip 14' }));
    await payable();
    await userEvent.click(button('Payment (F9)'));
    await typeCash('500');
    expect(await within(screen.getByRole('group', { name: /Concor/ })).findByText('The prescription is no longer valid.')).toBeInTheDocument();
  });

  // US-08-12-AC2: the page of the prescription may not show what was there before the sale
  it('makes the prescription be read again after the sale', async () => {
    const { queries } = openAs('/b/b1/pos?prescription=rx1', { permissions: pharmacist });
    queries.setQueryData(prescriptionKey('b1', 'rx1'), { data: { status: 'Verified' }, etag: '1' }); // as its page leaves it
    await userEvent.click(await screen.findByRole('button', { name: 'Add to the cart' }));
    await userEvent.click(screen.getByRole('button', { name: 'Remove Strip 14' }));
    await pay('100');
    expect(queries.getQueryState(prescriptionKey('b1', 'rx1'))!.isInvalidated).toBe(true);
  });

  // US-06-26-AC5: one sale, one patient
  it('refuses the prescription of another patient and opens the one of the address', async () => {
    api.on('GET /patients', () => ({ body: { items: [{ id: 'p9', patientCode: 'PAT-000009', fullName: 'Someone Else', maskedPhone: '•••0000', ageYears: 40, status: 'Active' }], page: 1, pageSize: 20, totalCount: 1 } }));
    await open(pharmacist, '/b/b1/pos?prescription=rx1');
    expect(await dialog().findByRole('button', { name: 'Add to the cart' })).toBeEnabled();
    expect(window.location.search).toBe('');
    await userEvent.click(dialog().getByRole('button', { name: 'Another prescription' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel' }));
    await userEvent.type(screen.getByRole('combobox', { name: 'Link a patient (optional)' }), 'some');
    await userEvent.click(await screen.findByRole('option', { name: /Someone Else/ }));
    await userEvent.click(button('Dispense a prescription'));
    await userEvent.click(await dialog().findByRole('button', { name: context.number }));
    expect(await dialog().findByText(/belongs to another patient/)).toBeInTheDocument();
    expect(dialog().getByRole('button', { name: 'Add to the cart' })).toBeDisabled();
  });

  // US-07-15-AC2: the cart has the file that was merged, the prescription the one that remains
  it('adds the prescription of a patient whose file in the cart was merged', async () => {
    api.on('GET /patients', () => ({ body: { items: [{ id: 'p9', patientCode: 'PAT-000009', fullName: 'Mona Before', maskedPhone: '•••0000', ageYears: 40, status: 'Active' }], page: 1, pageSize: 20, totalCount: 1 } }));
    api.on('GET /patients/p9', () => ({ body: { id: 'p9', status: 'Merged', mergedInto: { id: 'p1', patientCode: 'PAT-000001' } } }));
    await open(pharmacist);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link a patient (optional)' }), 'mona');
    await userEvent.click(await screen.findByRole('option', { name: /Mona Before/ }));
    await userEvent.click(button('Dispense a prescription'));
    await userEvent.click(await dialog().findByRole('button', { name: context.number }));
    await waitFor(() => expect(dialog().getByRole('button', { name: 'Add to the cart' })).toBeEnabled());
    expect(dialog().queryByText(/belongs to another patient/)).not.toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Add to the cart' }));
    expect(within(screen.getByRole('region', { name: 'Patient' })).queryByText('Mona Before')).not.toBeInTheDocument();
  });

  it('is in Arabic from right to left', async () => {
    check.matches = [match];
    openAs('/b/b1/pos?prescription=rx1', { permissions: pharmacist }, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'إضافة إلى السلة' }));
    expect(await screen.findByText('مريض الروشتة الموجودة في السلة.')).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('rtl');
  });
});
