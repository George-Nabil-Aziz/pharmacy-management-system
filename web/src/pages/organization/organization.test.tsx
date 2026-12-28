import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, me, openAs, stubApi } from '../../test/app';

stubApi();

const contact = { nameAr: 'صيدلية النور', nameEn: 'Al-Nour', governorate: 'Cairo', city: 'مدينة نصر', addressLine: '12 شارع الطيران', phone: '0223456789', email: 'info@example.eg' };
const organization = { ...contact, legalName: 'Al-Nour Pharmacy', taxRegistrationNumber: null, commercialRegistrationNumber: null };
const branch = { ...contact, email: null, code: 'CAI01', timeZone: 'Africa/Cairo', licenseNumber: null, licenseIssuer: null, licenseExpiryDate: null };
const read = ['org.organization.read', 'org.branches.read'];

describe('organization profile', () => {
  it('checks the values, sends them with the ETag and says that they are saved', async () => {
    api.on('GET /organization', () => ({ body: organization, etag: '7' }));
    api.on('PUT /organization', ({ body }) => ({ body, etag: '8' }));
    openAs('/settings/organization', { permissions: [...read, 'org.organization.update'] }, 'ar');
    const tax = await screen.findByLabelText('رقم التسجيل الضريبي');
    await userEvent.type(tax, '12345');
    await userEvent.click(screen.getByRole('button', { name: 'حفظ' }));
    expect(await screen.findByText('رقم التسجيل الضريبي 9 أرقام.')).toBeInTheDocument();
    expect(api.sent('PUT /organization')).toHaveLength(0);

    await userEvent.type(tax, '٦٧٨٩');
    await userEvent.click(screen.getByRole('button', { name: 'حفظ' }));
    expect(await screen.findByText('تم الحفظ.')).toBeInTheDocument();
    expect(api.sent('PUT /organization')[0].headers.get('If-Match')).toBe('7');
    expect(api.sent('PUT /organization')[0].body).toMatchObject({ taxRegistrationNumber: '123456789', governorate: 'Cairo' });
  });

  it('is only shown to those who may not change it', async () => {
    api.on('GET /organization', () => ({ body: organization, etag: '7' }));
    openAs('/settings/organization', { permissions: read });
    expect(await screen.findByLabelText('Legal name')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });

  it('reloads the newest values after somebody else changed them', async () => {
    let etag = '7';
    api.on('GET /organization', () => ({ body: { ...organization, city: etag === '7' ? 'Nasr City' : 'Maadi' }, etag }));
    api.on('PUT /organization', () => ({ status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    openAs('/settings/organization', { permissions: [...read, 'org.organization.update'] });
    await screen.findByLabelText('City or district');
    etag = '8';
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.getByLabelText('City or district')).toHaveValue('Maadi'));
  });
});

describe('unsaved profile', () => {
  it('asks before typed values are lost, but not after saving', async () => {
    api.on('GET /organization', () => ({ body: organization, etag: '7' }));
    api.on('PUT /organization', ({ body }) => ({ body, etag: '8' }));
    openAs('/settings/organization', { permissions: [...read, 'org.organization.update'] });
    await userEvent.type(await screen.findByLabelText('Legal name'), ' 2');
    await userEvent.click(screen.getAllByRole('link', { name: 'Home' })[0]);
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Stay on this page' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText('Saved.');
    await userEvent.click(screen.getAllByRole('link', { name: 'Home' })[0]);
    await waitFor(() => expect(window.location.pathname).toBe('/'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('branch profile', () => {
  it('sends an empty date as nothing and shows the refusal of the server', async () => {
    api.on('GET /branches/b1', () => ({ body: branch, etag: '3' }));
    api.on('PUT /branches/b1', () => ({ status: 409, body: { code: 'ORG.BRANCH_CODE_IMMUTABLE' } }));
    openAs('/settings/branches/b1', { permissions: [...read, 'org.branches.update'], branches: me.branches });
    const code = await screen.findByLabelText('Branch code');
    await userEvent.clear(code);
    await userEvent.type(code, 'cai02');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The code is part of issued document numbers');
    expect(api.sent('PUT /branches/b1')[0].body).toMatchObject({ code: 'CAI02', licenseExpiryDate: null });
  });
});
