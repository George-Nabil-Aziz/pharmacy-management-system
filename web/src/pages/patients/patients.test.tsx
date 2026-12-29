import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, me, openAs, stubApi } from '../../test/app';
import type { Allergy } from './allergy';
import { searchParams, type Patient } from './patients';

stubApi();

const patient: Patient = {
  id: 'p1', patientCode: 'PAT-000001', fullName: 'هالة محمود', mobilePhone: '+201012345678', email: null, addressLine: null, dateOfBirth: null, birthYear: 1980, ageYears: 46, gender: 'Female',
  status: 'Active', deactivatedAt: null, deactivationReason: null,
};
const penicillin: Allergy = {
  id: 'a1', ingredientNameEn: 'Amoxicillin', ingredientNameAr: 'أموكسيسيلين', substanceText: null, reaction: 'Rash', severity: 'Severe', source: 'PatientReported', status: 'Active', statusReason: null,
  recordedByName: 'سارة عادل', recordedAt: '2026-12-24T08:00:00Z', eTag: '5',
};
const cashier = ['patients.profiles.read'];
const pharmacist = [...cashier, 'patients.profiles.manage', 'patients.medical.read', 'patients.medical.manage', 'catalog.medicines.read'];

function serve(p: Patient = patient, items: Allergy[] = [penicillin]) {
  api.on('GET /patients', () => ({ body: { items: [{ ...p, maskedPhone: '•••••••5678' }], page: 1, pageSize: 25, totalCount: 1 } }));
  api.on('GET /patients/p1', () => ({ body: p, etag: '1' }));
  api.on('GET /patients/p1/consents', () => ({ body: { effective: { MedicalDataStorage: null, Notifications: 'Granted' }, items: [] } }));
  api.on('GET /patients/p1/allergies', () => ({ body: { allergyStatus: items.length > 0 ? 'HasAllergies' : 'Unknown', items } }));
}
const dialog = () => within(screen.getByRole('dialog'));

describe('patient search', () => {
  it('knows a code, a phone number and a name', () => {
    expect(searchParams('pat-000001')).toEqual({ code: 'pat-000001' });
    expect(searchParams('٣٤٥٦٧٨')).toEqual({ phone: '345678' });
    expect(searchParams('010 123')).toEqual({ phone: '010 123' });
    expect(searchParams('5678')).toBeNull();
    expect(searchParams('هالة')).toEqual({ q: 'هالة' });
    expect(searchParams('')).toBeNull();
  });

  it('asks for nothing before a search, and keeps what was typed out of the address', async () => {
    serve();
    openAs('/patients', { permissions: cashier }, 'ar');
    await screen.findByText(/^اكتب اسم المريض/);
    expect(api.sent('GET /patients')).toHaveLength(0);
    await userEvent.type(screen.getByLabelText(/^بحث/), '345678');
    expect(await screen.findByRole('link', { name: 'هالة محمود' })).toHaveAttribute('href', '/patients/p1');
    expect(screen.getByText('•••••••5678')).toBeInTheDocument();
    expect(api.sent('GET /patients').at(-1)?.url.searchParams.get('phone')).toBe('345678');
    expect(window.location.search).toBe('');
    expect(screen.queryByRole('link', { name: 'إضافة مريض' })).not.toBeInTheDocument();
  });

  it('is still there after Back from the record', async () => {
    serve();
    openAs('/patients', { permissions: cashier });
    await userEvent.type(await screen.findByLabelText(/^Search by name/), 'Hala');
    await userEvent.click(await screen.findByLabelText('Also show inactive files'));
    await userEvent.click(await screen.findByRole('link', { name: 'هالة محمود' }));
    await screen.findByText('Not asked yet');
    act(() => window.history.back());
    expect(await screen.findByLabelText(/^Search by name/)).toHaveValue('Hala');
    expect(screen.getByLabelText('Also show inactive files')).toBeChecked();
    expect(await screen.findByRole('link', { name: 'هالة محمود' })).toBeInTheDocument();
  });

  // Shared computers: names and phone numbers of patients are private.
  it.each(['u1', 'u2'])('is forgotten when the user signs out (next user: %s)', async (userId) => {
    serve();
    api.on('POST /auth/logout', () => ({ status: 204 }));
    openAs('/patients', { permissions: cashier });
    await userEvent.type(await screen.findByLabelText(/^Search by name/), 'Hala');
    await userEvent.click(await screen.findByRole('link', { name: 'هالة محمود' }));
    await screen.findByText('Not asked yet');
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    api.on('POST /auth/login', () => ({ body: { accessToken: 't2' } }));
    api.on('GET /auth/me', () => ({ body: { ...me, userId, permissions: cashier } }));
    await userEvent.type(await screen.findByLabelText('E-mail'), 'omar@example.eg');
    await userEvent.type(screen.getByLabelText('Password'), 'Nile-Pharma-2026{Enter}');
    await screen.findByRole('button', { name: 'Sign out' });
    const searches = api.sent('GET /patients').length;

    act(() => window.history.back());
    expect(await screen.findByLabelText(/^Search by name/)).toHaveValue('');
    expect(screen.queryByText('هالة محمود')).not.toBeInTheDocument();
    expect(api.sent('GET /patients')).toHaveLength(searches);
    expect(JSON.stringify(window.history.state)).not.toContain('Hala');
  });
});

describe('patient form', () => {
  it('sends one way to know the age and shows refusals under their field', async () => {
    serve();
    api.on('POST /patients', () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { mobilePhone: ['PATIENTS.INVALID_PHONE'], approximateAgeYears: ['PATIENTS.INVALID_BIRTH_DATE'] } } }));
    openAs('/patients/new', { permissions: pharmacist });
    await userEvent.type(await screen.findByLabelText('Full name'), 'Hala Mahmoud');
    await userEvent.type(screen.getByLabelText('Mobile number'), '123');
    await userEvent.selectOptions(screen.getByLabelText('Birth'), 'Approximate age');
    await userEvent.click(screen.getByRole('button', { name: 'Add the patient' }));
    expect(await screen.findByText('This field is required.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Approximate age (years)'), '٤٦');
    await userEvent.click(screen.getByRole('button', { name: 'Add the patient' }));
    await waitFor(() => expect(screen.getByLabelText('Mobile number')).toHaveAccessibleDescription(/Enter an Egyptian mobile number/));
    expect(api.sent('POST /patients')[0].body).toEqual({ fullName: 'Hala Mahmoud', mobilePhone: '123', gender: null, dateOfBirth: null, birthYear: null, approximateAgeYears: 46, email: '', addressLine: '' });
  });
});

describe('possible duplicates', () => {
  const candidate = { id: 'p9', patientCode: 'PAT-000009', fullName: 'Hala Mahmoud', maskedPhone: '•••••••5678', ageYears: 46 };
  const duplicate = () => ({ status: 409, body: { code: 'PATIENTS.POSSIBLE_DUPLICATE', candidates: [candidate] } });

  // US-07-14-AC1, AC2
  it('shows who is like the new patient, and adds somebody else only with the values that were compared', async () => {
    serve();
    api.on('POST /patients', duplicate);
    openAs('/patients/new', { permissions: pharmacist });
    await userEvent.type(await screen.findByLabelText('Full name'), 'Hala');
    await userEvent.type(screen.getByLabelText('Mobile number'), '01012345678');
    await userEvent.click(screen.getByRole('button', { name: 'Add the patient' }));
    expect(await screen.findByText('Hala Mahmoud')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('registered already');
    expect(screen.getByText('PAT-000009')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the file' })).toHaveAttribute('href', '/patients/p9');
    expect(api.sent('POST /patients')[0].body).not.toHaveProperty('confirmNotDuplicate');

    await userEvent.type(screen.getByLabelText('Full name'), ' Mahmoud');
    await userEvent.click(screen.getByRole('button', { name: 'It is somebody else, add the patient' }));
    await waitFor(() => expect(api.sent('POST /patients')).toHaveLength(2));
    expect(api.sent('POST /patients')[1].body).not.toHaveProperty('confirmNotDuplicate');

    api.on('POST /patients', () => ({ status: 201, body: patient }));
    await userEvent.click(await screen.findByRole('button', { name: 'It is somebody else, add the patient' }));
    await screen.findByText('The patient was added.');
    expect(api.sent('POST /patients')[2].body).toMatchObject({ fullName: 'Hala Mahmoud', confirmNotDuplicate: true });
  });

  // US-07-14-AC4, AC5
  it('lists the pairs with their reasons for who may merge', async () => {
    serve();
    api.on('GET /patients/duplicate-candidates', () => ({ body: { items: [{ first: { ...candidate, status: 'Active' }, second: { ...candidate, id: 'p1', fullName: 'هالة محمود', status: 'Active' }, matchReasons: ['SamePhone', 'SameNameAndBirthYear'] }], page: 1, pageSize: 25, totalCount: 1 } }));
    openAs('/patients', { permissions: [...pharmacist, 'patients.profiles.merge'] });
    await userEvent.click(await screen.findByRole('link', { name: 'Possible duplicates' }));
    expect(await screen.findByText('Same phone, Same name and year of birth')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /هالة محمود/ })).toHaveAttribute('href', '/patients/p1');
  });

  it('does not offer the list to others', async () => {
    serve();
    openAs('/patients', { permissions: pharmacist });
    await screen.findByRole('link', { name: 'Add a patient' });
    expect(screen.queryByRole('link', { name: 'Possible duplicates' })).not.toBeInTheDocument();
  });
});

describe('unsaved patient', () => {
  const leave = () => userEvent.click(screen.getByRole('link', { name: 'Cancel' }));

  it('asks before typed values are lost', async () => {
    serve();
    openAs('/patients/new', { permissions: pharmacist });
    await userEvent.type(await screen.findByLabelText('Full name'), 'Hala');
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
    await leave();
    await userEvent.click(dialog().getByRole('button', { name: 'Stay on this page' }));
    expect(screen.getByLabelText('Full name')).toHaveValue('Hala');
    await leave();
    await userEvent.click(dialog().getByRole('button', { name: 'Leave without saving' }));
    expect(await screen.findByLabelText(/^Search by name/)).toBeInTheDocument();
  });

  it('asks nothing when nothing was changed, or after saving', async () => {
    serve();
    api.on('PUT /patients/p1', () => ({ body: patient, etag: '2' }));
    openAs('/patients/p1/edit', { permissions: pharmacist });
    const name = await screen.findByLabelText('Full name');
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
    await userEvent.type(name, ' 2');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText('Not asked yet');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('link', { name: 'Edit details' }));
    await screen.findByLabelText('Full name');
    await leave();
    expect(await screen.findByText('Not asked yet')).toBeInTheDocument();
  });
});

describe('birth of a patient', () => {
  it('forgets a wrong year when another way is chosen', async () => {
    serve();
    api.on('POST /patients', () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { mobilePhone: ['PATIENTS.INVALID_PHONE'] } } }));
    openAs('/patients/new', { permissions: pharmacist });
    await userEvent.type(await screen.findByLabelText('Full name'), 'Hala Mahmoud');
    await userEvent.type(screen.getByLabelText('Mobile number'), '123');
    const birth = screen.getByLabelText<HTMLSelectElement>('Birth');
    await userEvent.selectOptions(birth, 'year');
    await userEvent.type(screen.getByLabelText(/Year/i), '80');
    await userEvent.selectOptions(birth, 'none');
    await userEvent.click(screen.getByRole('button', { name: 'Add the patient' }));
    await waitFor(() => expect(api.sent('POST /patients')).toHaveLength(1));
  });
});

describe('patient page', () => {
  it('reads medical data only when the user opens it, and names the branch', async () => {
    serve();
    openAs('/patients/p1', { permissions: pharmacist });
    await screen.findByRole('heading', { name: 'هالة محمود' });
    await screen.findByText('Not asked yet');
    expect(screen.getByText('Year 1980')).toBeInTheDocument();
    expect(api.sent('GET /patients/p1/allergies')).toHaveLength(0);

    await userEvent.click(screen.getByRole('button', { name: 'Show the allergies' }));
    expect(await screen.findByText('Amoxicillin')).toBeInTheDocument();
    expect(api.sent('GET /patients/p1/allergies')).toHaveLength(1);
    expect(api.sent('GET /patients/p1/allergies')[0].headers.get('X-Branch-Id')).toBe('b1');
    expect(screen.queryByRole('button', { name: 'Show the log' })).not.toBeInTheDocument();
  });

  it('offers no medical data and no changes to a cashier', async () => {
    serve();
    openAs('/patients/p1', { permissions: cashier });
    await screen.findByText('Not asked yet');
    expect(within(screen.getByRole('main')).queryAllByRole('button')).toHaveLength(0);
    expect(screen.queryByText('Allergies')).not.toBeInTheDocument();
  });

  it('records a consent with how it was given', async () => {
    serve();
    api.on('POST /patients/p1/consents', () => ({ status: 201, body: {} }));
    openAs('/patients/p1', { permissions: pharmacist }, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'تسجيل الموافقة: حفظ البيانات الطبية' }));
    await userEvent.selectOptions(dialog().getByLabelText('طريقة الموافقة'), 'كتابيًا');
    await userEvent.click(dialog().getByRole('button', { name: 'حفظ' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent('POST /patients/p1/consents')[0].body).toEqual({ purpose: 'MedicalDataStorage', status: 'Granted', method: 'Written', note: '' });
    expect(api.sent('GET /patients/p1/consents')).toHaveLength(2);
  });

  it('adds an allergy to an ingredient, and explains a missing consent', async () => {
    serve(patient, []);
    let consent = false;
    api.on('GET /catalog/active-ingredients', () => ({ body: { items: [{ id: 'i1', nameEn: 'Amoxicillin', nameAr: null, isActive: true, etag: 'x' }], page: 1, pageSize: 20, totalCount: 1 } }));
    api.on('POST /patients/p1/allergies', () => (consent ? { status: 201, body: penicillin } : { status: 422, body: { code: 'PATIENTS.CONSENT_REQUIRED' } }));
    openAs('/patients/p1', { permissions: pharmacist });
    await userEvent.click(await screen.findByRole('button', { name: 'Show the allergies' }));
    expect(await screen.findByRole('button', { name: 'Record: no known allergies' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Add an allergy' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/^Choose the active ingredient/)).toBeInTheDocument();
    await userEvent.type(dialog().getByRole('combobox', { name: 'Active ingredient' }), 'amox');
    await userEvent.click(await dialog().findByRole('option', { name: 'Amoxicillin' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    // The alert of the first attempt stays until the server has answered.
    await waitFor(() => expect(dialog().getByRole('alert')).toHaveTextContent("First record the patient's consent"));
    consent = true;
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent('POST /patients/p1/allergies').at(-1)?.body).toEqual({ activeIngredientId: 'i1', substanceText: null, severity: 'Unknown', source: 'PatientReported', reaction: '' });
  });

  it('opens the access log only on request, for those who may read it', async () => {
    serve();
    api.on('GET /patients/p1/access-logs', () => ({ body: { items: [{ id: 'l1', userName: 'سارة عادل', branchName: null, dataCategories: ['AllergyStatus', 'Allergies'], occurredAt: '2026-12-24T08:00:00Z' }], nextCursor: null } }));
    openAs('/patients/p1', { permissions: [...cashier, 'patients.access-logs.read'] }, 'ar');
    const open = await screen.findByRole('button', { name: 'عرض السجل' });
    expect(api.sent('GET /patients/p1/access-logs')).toHaveLength(0);
    await userEvent.click(open);
    expect(await screen.findByText('حالة الحساسية، الحساسية')).toBeInTheDocument();
  });
});

describe('national ID', () => {
  const collect = (value: boolean) => api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'CollectNationalId', value }] } }));

  it('is asked for only when the pharmacy collects it', async () => {
    serve();
    collect(false);
    openAs('/patients/new', { permissions: pharmacist });
    await screen.findByLabelText('Full name');
    expect(screen.queryByLabelText('National ID')).not.toBeInTheDocument();
  });

  it('is sent with a new patient, in any digits, and checked before', async () => {
    serve();
    collect(true);
    api.on('POST /patients', () => ({ status: 201, body: patient }));
    openAs('/patients/new', { permissions: pharmacist });
    await userEvent.type(await screen.findByLabelText('National ID'), '٢٩٠٠١٠١١٢٣');
    await userEvent.type(screen.getByLabelText('Full name'), 'Hala Mahmoud');
    await userEvent.type(screen.getByLabelText('Mobile number'), '01012345678');
    await userEvent.click(screen.getByRole('button', { name: 'Add the patient' }));
    expect(await screen.findByText('The national ID has 14 digits.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('National ID'), '٤٥٦٧');
    await userEvent.click(screen.getByRole('button', { name: 'Add the patient' }));
    await waitFor(() => expect(api.sent('POST /patients')[0].body).toMatchObject({ nationalId: '29001011234567' }));
  });

  it('stays when nothing was typed, and can be removed', async () => {
    serve({ ...patient, nationalIdMasked: '••••••••••4567' });
    collect(true);
    api.on('PUT /patients/p1', () => ({ body: patient, etag: '2' }));
    openAs('/patients/p1/edit', { permissions: pharmacist });
    expect(await screen.findByText(/Recorded: .*••••••••••4567/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Address'), 'Giza');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent('PUT /patients/p1')).toHaveLength(1));
    expect(api.sent('PUT /patients/p1')[0].body).not.toHaveProperty('nationalId');
    await userEvent.click(await screen.findByRole('link', { name: 'Edit details' }));
    await userEvent.click(await screen.findByLabelText('Remove the recorded national ID'));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent('PUT /patients/p1')[1].body).toMatchObject({ nationalId: '' }));
  });

  it('is shown whole only on request, and to those who may ask', async () => {
    serve({ ...patient, nationalIdMasked: '••••••••••4567' });
    api.on('POST /patients/p1/national-id/reveal', () => ({ body: { nationalId: '29001011234567' } }));
    const { unmount } = openAs('/patients/p1', { permissions: pharmacist }, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'عرض الرقم كاملًا' }));
    expect(await screen.findByText('29001011234567')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'إخفاء الرقم' }));
    expect(screen.queryByText('29001011234567')).not.toBeInTheDocument();
    unmount();
    openAs('/patients/p1', { permissions: cashier });
    expect(await screen.findByText('••••••••••4567')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Show the whole number' })).not.toBeInTheDocument();
  });
});
