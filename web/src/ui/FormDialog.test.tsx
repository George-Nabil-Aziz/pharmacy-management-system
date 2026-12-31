import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { act } from 'react';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../test/app';

stubApi();

const patient = { id: 'p1', patientCode: 'PAT-000001', fullName: 'Hala', mobilePhone: '+201012345678', email: null, addressLine: null, dateOfBirth: null, birthYear: null, ageYears: null, gender: null, status: 'Active', deactivatedAt: null, deactivationReason: null };
const dialog = (name: string) => within(screen.getByRole('dialog', { name }));
const UNSAVED = 'You have unsaved work';

async function openDialog() {
  api.on('GET /patients/p1', () => ({ body: patient, etag: '1' }));
  api.on('GET /patients/p1/consents', () => ({ body: { effective: { MedicalDataStorage: null, Notifications: null }, items: [] } }));
  openAs('/patients/p1', { permissions: ['patients.profiles.read', 'patients.profiles.manage'] });
  await userEvent.click(await screen.findByRole('button', { name: 'Deactivate' }));
  return dialog('Deactivate the file of the patient');
}

// Known limit of OWNER-QUESTIONS-REVIEW section 2, closed 2026-12-29
describe('a dialog with typed values', () => {
  it('asks before Cancel loses them', async () => {
    const form = await openDialog();
    await userEvent.type(form.getByLabelText('Reason'), 'Moved');
    await userEvent.click(form.getByRole('button', { name: 'Cancel' }));
    await userEvent.click(dialog(UNSAVED).getByRole('button', { name: 'Continue' }));
    expect(form.getByLabelText('Reason')).toHaveValue('Moved');
    expect(screen.queryByRole('dialog', { name: UNSAVED })).not.toBeInTheDocument();

    await userEvent.click(form.getByRole('button', { name: 'Cancel' }));
    await userEvent.click(dialog(UNSAVED).getByRole('button', { name: 'Close without saving' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('asks before Esc loses them, also when the browser closes it at once', async () => {
    const form = await openDialog();
    await userEvent.type(form.getByLabelText('Reason'), 'Moved');
    const element = screen.getByRole<HTMLDialogElement>('dialog');
    const esc = new Event('cancel', { cancelable: true });
    act(() => void element.dispatchEvent(esc));
    expect(esc.defaultPrevented).toBe(true);
    await userEvent.click(dialog(UNSAVED).getByRole('button', { name: 'Continue' }));

    act(() => {
      element.close();
      element.dispatchEvent(new Event('close'));
    });
    expect(element.open).toBe(true);
    expect(dialog(UNSAVED).getByText(/what you typed is lost/)).toBeInTheDocument();
    expect(form.getByLabelText('Reason')).toHaveValue('Moved');
  });

  it('asks before the Back button or a reload loses them', async () => {
    api.on('GET /patients', () => ({ body: { items: [], page: 1, pageSize: 25, totalCount: 0 } }));
    const form = await openDialog();
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
    await userEvent.type(form.getByLabelText('Reason'), 'Moved');
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  });

  it('asks nothing when nothing was typed or it was taken back, or when it was saved', async () => {
    let form = await openDialog();
    await userEvent.click(form.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Deactivate' }));
    form = dialog('Deactivate the file of the patient');
    await userEvent.type(form.getByLabelText('Reason'), 'x{Backspace}');
    await userEvent.click(form.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    api.on('POST /patients/p1/deactivate', () => ({ body: { ...patient, status: 'Inactive' }, etag: '2' }));
    await userEvent.click(screen.getByRole('button', { name: 'Deactivate' }));
    form = dialog('Deactivate the file of the patient');
    await userEvent.type(form.getByLabelText('Reason'), 'Moved abroad');
    await userEvent.click(form.getByRole('button', { name: 'Deactivate' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe.each([
  ['/suppliers/new', 'procurement.suppliers.manage', 'Name in English', 'GET /suppliers'],
  ['/catalog/medicines/new', 'catalog.medicines.create', 'Trade name in English', 'GET /catalog/medicines'],
])('the form %s', (path, permission, label, list) => {
  it('asks before typed values are lost', async () => {
    const page = () => ({ body: { items: [], page: 1, pageSize: 25, totalCount: 0 } });
    for (const name of [list, 'GET /catalog/dosage-forms', 'GET /catalog/tax-categories', 'GET /catalog/manufacturers']) api.on(name, page);
    api.on('GET /catalog/categories/tree', () => ({ body: [] }));
    openAs(path, { permissions: [permission, 'procurement.suppliers.read', 'catalog.medicines.read'] });
    const field = await screen.findByLabelText(new RegExp(label));
    await userEvent.type(field, 'Something');
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(dialog(UNSAVED).getByRole('button', { name: 'Stay on this page' }));
    expect(field).toHaveValue('Something');
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(dialog(UNSAVED).getByRole('button', { name: 'Leave without saving' }));
    await waitFor(() => expect(window.location.pathname).toBe(path.replace('/new', '')));
  });
});
