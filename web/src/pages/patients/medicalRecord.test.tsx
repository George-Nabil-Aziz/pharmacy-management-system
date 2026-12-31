import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Condition } from './condition';
import type { PatientNote } from './Notes';
import type { Patient } from './patients';
import type { TimelineItem } from './Timeline';

stubApi();

const patient: Patient = {
  id: 'p1', patientCode: 'PAT-000001', fullName: 'هالة محمود', mobilePhone: '+201012345678', email: null, addressLine: null, dateOfBirth: null, birthYear: 1980, ageYears: 46, gender: 'Female',
  status: 'Active', deactivatedAt: null, deactivationReason: null,
};
const condition: Condition = {
  id: 'c1', name: 'Hypertension', code: 'I10', codeSystem: 'ICD-10', onsetYear: 2019, status: 'Active', statusReason: null, recordedByName: 'سارة عادل', recordedAt: '2026-12-24T08:00:00Z', eTag: '5',
};
const note: PatientNote = { id: 'n1', text: 'Prefers syrups', amendsNoteId: null, isAmended: true, authorName: 'سارة عادل', createdAt: '2026-12-24T08:00:00Z' };
const reader = ['patients.profiles.read', 'patients.medical.read'];
const pharmacist = [...reader, 'patients.medical.manage'];

function serve(p: Partial<Patient> = {}) {
  api.on('GET /patients/p1', () => ({ body: { ...patient, ...p }, etag: '1' }));
  api.on('GET /patients/p1/consents', () => ({ body: { effective: { MedicalDataStorage: 'Granted', Notifications: null }, items: [] } }));
}
const dialog = () => within(screen.getByRole('dialog'));

describe('timeline', () => {
  const event = (type: TimelineItem['type'], more: Partial<TimelineItem> = {}): TimelineItem => ({
    id: `${type}${more.id ?? ''}`, type, occurredAt: '2026-12-24T08:00:00Z', branchId: 'b1', branchName: 'المعادي', userName: 'سارة عادل', reference: null, status: null, linkTarget: 'Profile', linkId: 'p1', mergedFrom: null, ...more,
  });

  // US-07-12-AC1, AC3
  it('is read only when asked for, piece by piece, with links to the documents', async () => {
    serve();
    api.on('GET /patients/p1/timeline', ({ url }) => {
      if (url.searchParams.get('types')) return { body: { items: [event('NoteAdded')], nextCursor: null } };
      if (url.searchParams.get('cursor')) return { body: { items: [event('ProfileCreated', { mergedFrom: 'PAT-000009' })], nextCursor: null } };
      return {
        body: {
          items: [
            event('Sale', { reference: 'CAI01-INV-1', status: 'Voided', linkTarget: 'Sale', linkId: 's1' }), event('Dispensing', { reference: 'CAI01-RX-1', status: 'Reversed', linkTarget: 'Prescription', linkId: 'r1' }),
            event('ConsentChanged', { reference: 'Notifications', status: 'Withdrawn' }),
          ],
          nextCursor: 'next',
        },
      };
    });
    openAs('/patients/p1', { permissions: [...reader, 'sales.sales.read', 'prescriptions.prescriptions.read'] });
    const open = await screen.findByRole('button', { name: 'Show the timeline' });
    expect(screen.getByText(/medical events included\. Your name/)).toBeInTheDocument();
    expect(api.sent('GET /patients/p1/timeline')).toHaveLength(0);
    await userEvent.click(open);
    const list = within(await screen.findByRole('table', { name: 'Timeline' }));
    expect(list.getByRole('link', { name: 'CAI01-INV-1' })).toHaveAttribute('href', '/b/b1/sales/s1');
    expect(list.getByRole('link', { name: 'CAI01-RX-1' })).toHaveAttribute('href', '/b/b1/prescriptions/r1');
    expect(list.getByText(/taken back/)).toBeInTheDocument();
    expect(list.getByText(/Does not agree/)).toBeInTheDocument();
    expect(api.sent('GET /patients/p1/timeline')[0].headers.get('X-Branch-Id')).toBe('b1');

    await userEvent.click(screen.getByRole('button', { name: 'Show more' }));
    expect(await screen.findByText(/From the merged file .*PAT-000009/)).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Show'), 'Note added');
    await waitFor(() => expect(api.sent('GET /patients/p1/timeline').at(-1)?.url.searchParams.get('types')).toBe('NoteAdded'));
  });

  // US-07-12-AC2
  it('offers no medical types without the permission', async () => {
    serve();
    api.on('GET /patients/p1/timeline', () => ({ body: { items: [event('ProfileCreated')], nextCursor: null } }));
    openAs('/patients/p1', { permissions: ['patients.profiles.read'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Show the timeline' }));
    const options = within(await screen.findByLabelText('Show')).getAllByRole('option');
    expect(options.map((o) => o.textContent)).toEqual(['Everything', 'Registered', 'Details changed', 'Consent', 'Sale']);
  });
});

describe('chronic conditions', () => {
  it('are asked for only on request, and a new one is recorded as it was told', async () => {
    serve();
    let items: Condition[] = [];
    api.on('GET /patients/p1/conditions', () => ({ body: { items } }));
    api.on('POST /patients/p1/conditions', () => {
      items = [condition];
      return { status: 201, body: condition };
    });
    openAs('/patients/p1', { permissions: pharmacist });
    const open = await screen.findByRole('button', { name: 'Show the chronic conditions' });
    expect(api.sent('GET /patients/p1/conditions')).toHaveLength(0);
    await userEvent.click(open);
    await userEvent.click(await screen.findByRole('button', { name: 'Add a chronic condition' }));
    expect(dialog().getByText(/never concludes or suggests/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Condition'), 'Hypertension');
    await userEvent.type(dialog().getByLabelText('Since (year)'), '٢٠١٩');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('ICD-10 I10')).toBeInTheDocument();
    expect(api.sent('POST /patients/p1/conditions')[0].body).toEqual({ name: 'Hypertension', code: null, codeSystem: null, onsetYear: 2019 });
    expect(api.sent('POST /patients/p1/conditions')[0].headers.get('X-Branch-Id')).toBe('b1');
  });

  it('are edited with their version and closed with a reason', async () => {
    serve();
    api.on('GET /patients/p1/conditions', () => ({ body: { items: [condition] } }));
    api.on('PUT /patients/p1/conditions/c1', () => ({ body: condition }));
    api.on('POST /patients/p1/conditions/c1/status', () => ({ body: condition }));
    openAs('/patients/p1', { permissions: pharmacist }, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'عرض الأمراض المزمنة' }));
    await userEvent.click(await screen.findByRole('button', { name: 'تعديل Hypertension' }));
    await userEvent.click(dialog().getByRole('button', { name: 'حفظ' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent('PUT /patients/p1/conditions/c1')[0].headers.get('If-Match')).toBe('5');
    await userEvent.click(screen.getByRole('button', { name: 'تغيير حالة Hypertension' }));
    await userEvent.type(dialog().getByLabelText('السبب'), 'لم تعد موجودة');
    await userEvent.click(dialog().getByRole('button', { name: 'حفظ' }));
    await waitFor(() => expect(api.sent('POST /patients/p1/conditions/c1/status')[0].body).toEqual({ status: 'Resolved', reason: 'لم تعد موجودة' }));
  });

  it('cannot be changed by somebody who only reads, or in an inactive file', async () => {
    serve({ status: 'Inactive', deactivatedAt: '2026-12-24T08:00:00Z', deactivationReason: 'Moved' });
    api.on('GET /patients/p1/conditions', () => ({ body: { items: [condition] } }));
    openAs('/patients/p1', { permissions: pharmacist });
    await userEvent.click(await screen.findByRole('button', { name: 'Show the chronic conditions' }));
    await screen.findByText('Hypertension');
    expect(screen.queryByRole('button', { name: 'Edit Hypertension' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a chronic condition' })).not.toBeInTheDocument();
  });
});

describe('pharmacist notes', () => {
  it('show a correction beneath the note and never offer to change one', async () => {
    serve();
    const correction = { ...note, id: 'n2', text: 'Prefers tablets', amendsNoteId: 'n1', isAmended: false };
    api.on('GET /patients/p1/notes', () => ({ body: { items: [note, correction] } }));
    api.on('POST /patients/p1/notes', () => ({ status: 201, body: note }));
    openAs('/patients/p1', { permissions: pharmacist });
    await userEvent.click(await screen.findByRole('button', { name: 'Show the notes' }));
    const list = (await screen.findByText('Prefers syrups')).closest('ul')!;
    expect(within(list).getAllByRole('listitem').map((li) => within(li).queryByText('Corrected') !== null)).toEqual([true, false]);
    expect(within(list).queryByRole('button', { name: /edit|delete/i })).not.toBeInTheDocument();
    await userEvent.click(within(list).getAllByRole('button', { name: /^Write a correction/ })[0]);
    expect(dialog().getByText('Prefers syrups')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/at most 2,000 characters/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Note'), 'Both are fine');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent('POST /patients/p1/notes')[0].body).toEqual({ text: 'Both are fine', amendsNoteId: 'n1' }));
  });

  it('are only read by a manager', async () => {
    serve();
    api.on('GET /patients/p1/notes', () => ({ body: { items: [note] } }));
    openAs('/patients/p1', { permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: 'Show the notes' }));
    await screen.findByText('Prefers syrups');
    expect(screen.queryByRole('button', { name: /correction|Add a note/ })).not.toBeInTheDocument();
  });
});

describe('history of a patient', () => {
  const page = (items: unknown[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });
  const line = {
    id: 'l1', medicineId: 'm1', medicineNameEn: 'Panadol', medicineNameAr: 'بنادول', quantityBaseUnits: 20, returnedQuantityBaseUnits: 10, baseUnitNameEn: 'tablet', baseUnitNameAr: 'قرص', date: '2026-12-24', soldAt: '2026-12-24T08:00:00Z',
    branchId: 'b2', branchName: 'Alexandria', saleId: 's1', saleNumber: 'ALX02-INV-2026-000001', isVoided: false, prescriptionId: 'rx1', prescriptionNumber: 'ALX02-RX-2026-000001',
  };

  it('shows past medicines on request, with links for those who may open them', async () => {
    serve();
    api.on('GET /patients/p1/medication-history', () => ({ body: page([line]) }));
    openAs('/patients/p1', { permissions: [...reader, 'prescriptions.prescriptions.read'] });
    const open = await screen.findByRole('button', { name: 'Show the past medicines' });
    expect(api.sent('GET /patients/p1/medication-history')).toHaveLength(0);
    await userEvent.click(open);
    expect(await screen.findByText('10 returned')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: line.prescriptionNumber })).toHaveAttribute('href', '/b/b2/prescriptions/rx1');
    expect(screen.queryByRole('link', { name: line.saleNumber })).not.toBeInTheDocument();
    await userEvent.click(screen.getByLabelText('Also show voided sales'));
    await waitFor(() => expect(api.sent('GET /patients/p1/medication-history').at(-1)?.url.searchParams.get('includeVoided')).toBe('true'));
  });

  it('shows the sales without medicines to whoever may see sales', async () => {
    serve();
    api.on('GET /patients/p1/purchase-history', () => ({ body: page([{ id: 's1', saleNumber: line.saleNumber, date: '2026-12-24', branchId: 'b1', branchName: 'Cairo', totalAmount: 20, status: 'PartiallyReturned' }]) }));
    openAs('/patients/p1', { permissions: ['patients.profiles.read', 'sales.sales.read'] });
    expect(await screen.findByRole('link', { name: line.saleNumber })).toHaveAttribute('href', '/b/b1/sales/s1');
    expect(screen.getByText('Partly returned')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /past medicines|prescriptions/ })).not.toBeInTheDocument();
  });
});

describe('requests of a patient about their data', () => {
  const owner = ['patients.profiles.read', 'patients.data.export', 'patients.data.anonymize'];

  it('are only shown to those who may answer them', async () => {
    serve();
    openAs('/patients/p1', { permissions: pharmacist });
    await screen.findByRole('button', { name: 'Show the notes' });
    expect(screen.queryByText('Requests of the patient about their data')).not.toBeInTheDocument();
  });

  it('start the copy in the background', async () => {
    serve();
    api.on('POST /patients/p1/exports', () => ({ status: 202, body: { id: 'e1', status: 'Queued' } }));
    openAs('/patients/p1', { permissions: owner });
    await userEvent.click(await screen.findByRole('button', { name: 'Copy of the patient data' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Make the copy' }));
    expect(await screen.findByRole('link', { name: 'Open my files' })).toHaveAttribute('href', '/exports');
    expect(api.sent('POST /patients/p1/exports')[0].headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('anonymize only with the code and a reason, and say what is in the way', async () => {
    serve();
    let answer: { status?: number; body: unknown } = { status: 409, body: { code: 'PATIENTS.ANONYMIZATION_NOT_PERMITTED', blockingReasons: ['ActivePrescription'] } };
    api.on('POST /patients/p1/anonymize', () => answer);
    openAs('/patients/p1', { permissions: owner });
    await userEvent.click(await screen.findByRole('button', { name: 'Anonymize the patient' }));
    expect(dialog().getByText(/cannot be undone/)).toBeInTheDocument();
    const confirm = dialog().getByRole('button', { name: 'Anonymize for good' });
    await userEvent.click(confirm);
    expect(await dialog().findByText('This field is required.')).toBeInTheDocument();
    expect(api.sent('POST /patients/p1/anonymize')).toHaveLength(0);
    await userEvent.type(dialog().getByLabelText(/Type the patient code/), 'PAT-000001');
    await userEvent.type(dialog().getByLabelText('Reason'), 'Asked in writing');
    await userEvent.click(confirm);
    expect(await dialog().findByText(/prescription that is not finished/)).toBeInTheDocument();
    answer = { body: { id: 'p1', status: 'Anonymized' } };
    serve({ status: 'Anonymized', fullName: 'Anonymized patient', mobilePhone: null, gender: null, birthYear: null, ageYears: null, anonymizedAt: '2026-12-28T10:00:00Z' });
    await userEvent.click(confirm);
    expect(await screen.findByText(/This patient was anonymized on/)).toBeInTheDocument();
    expect(screen.queryByText('هالة محمود')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Anonymize the patient' })).not.toBeInTheDocument();
    const keys = api.sent('POST /patients/p1/anonymize').map((r) => r.headers.get('Idempotency-Key'));
    expect(keys[0]).toBe(keys[1]); // the same request again
    expect(api.sent('POST /patients/p1/anonymize')[0].body).toEqual({ confirmationCode: 'PAT-000001', reason: 'Asked in writing' });
  });
});
