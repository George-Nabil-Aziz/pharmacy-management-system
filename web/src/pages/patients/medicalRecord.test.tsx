import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Condition } from './condition';
import type { PatientNote } from './Notes';
import type { Patient } from './patients';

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
