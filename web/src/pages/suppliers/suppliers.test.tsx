import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Contact, Supplier } from './suppliers';

stubApi();

const contact: Contact = { id: 'k1', name: 'هاني سمير', jobTitle: 'مندوب', phone: '+201012345678', email: null, notes: null, isPrimary: true, eTag: '5' };
const supplier: Supplier = {
  id: 's1', code: 'SUP-00001', nameAr: 'ابن سينا فارما', nameEn: 'Ibnsina Pharma', taxRegistrationNumber: '200123456', commercialRegistrationNumber: null, paymentTermsDays: 30, creditLimit: 50000,
  phone: '+20223456789', email: null, address: null, notes: null, status: 'Active', deactivatedAt: null, deactivationReason: null, contacts: [contact],
};
const read = ['procurement.suppliers.read'];
const manage = [...read, 'procurement.suppliers.manage'];

function serve(s: Supplier = supplier) {
  api.on('GET /suppliers', () => ({ body: { items: [s], page: 1, pageSize: 25, totalCount: 1 } }));
  api.on('GET /suppliers/s1', () => ({ body: s, etag: '1' }));
}
const dialog = () => within(screen.getByRole('dialog'));

describe('suppliers', () => {
  it('are searched on the server; a reader gets no actions', async () => {
    serve();
    openAs('/suppliers', { permissions: read }, 'ar');
    expect(await screen.findByRole('link', { name: 'ابن سينا فارما' })).toHaveAttribute('href', '/suppliers/s1');
    expect(screen.getByText('30 يومًا')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(/^بحث/), 'sina');
    await userEvent.selectOptions(screen.getByLabelText('الحالة'), 'موقوف');
    await waitFor(() => expect(api.sent('GET /suppliers').at(-1)?.url.search).toBe('?search=sina&status=Inactive'));
    expect(screen.queryByRole('link', { name: 'إضافة مورد' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('link', { name: 'ابن سينا فارما' }));
    await screen.findByText('هاني سمير');
    expect(screen.queryByText('حد الائتمان')).not.toBeInTheDocument();
    expect(within(screen.getByRole('main')).queryAllByRole('button')).toHaveLength(0);
  });

  it('need one name, and show what the server refuses under its field', async () => {
    serve();
    api.on('POST /suppliers', ({ body }) =>
      (body as { phone: string }).phone === '12' ? { status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { phone: ['PROCUREMENT.PHONE_INVALID'] } } } : { status: 409, body: { code: 'PROCUREMENT.SUPPLIER_TAX_NUMBER_DUPLICATE' } });
    openAs('/suppliers/new', { permissions: [...manage, 'procurement.supplier-ledger.read'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Add the supplier' }));
    expect(await screen.findByText(/Enter the name in Arabic or in English/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Name in English'), 'Ibnsina');
    await userEvent.type(screen.getByLabelText('Phone'), '12');
    await userEvent.type(screen.getByLabelText('Credit limit (EGP)'), '٥٠٠٠٠٫٥');
    await userEvent.click(screen.getByRole('button', { name: 'Add the supplier' }));
    await waitFor(() => expect(screen.getByLabelText('Phone')).toHaveAccessibleDescription('Enter a valid Egyptian phone number.'));
    expect(api.sent('POST /suppliers')[0].body).toMatchObject({ nameEn: 'Ibnsina', paymentTermsDays: 0, creditLimit: '50000.5' });
    await userEvent.clear(screen.getByLabelText('Phone'));
    await userEvent.click(screen.getByRole('button', { name: 'Add the supplier' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Another supplier has this tax registration number.');
  });

  it('change their status with a reason of ten characters', async () => {
    serve();
    api.on('POST /suppliers/s1/deactivate', () => ({ body: { ...supplier, status: 'Inactive', deactivatedAt: '2026-12-24T08:00:00Z', deactivationReason: 'Late deliveries' }, etag: '2' }));
    openAs('/suppliers/s1', { permissions: manage });
    await userEvent.click(await screen.findByRole('button', { name: 'Deactivate' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Late');
    await userEvent.click(dialog().getByRole('button', { name: 'Deactivate' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Reason'), ' deliveries');
    await userEvent.click(dialog().getByRole('button', { name: 'Deactivate' }));
    expect(await screen.findByRole('button', { name: 'Reactivate' })).toBeInTheDocument();
    expect(screen.getByText('Late deliveries')).toBeInTheDocument();
  });

  it('keep their contacts: an edit sends the version of the contact and can reload it', async () => {
    let current = contact;
    serve();
    api.on('GET /suppliers/s1', () => ({ body: { ...supplier, contacts: [current] }, etag: '1' }));
    api.on('PUT /suppliers/s1/contacts/k1', ({ headers, body }) => {
      if (headers.get('If-Match') !== '6') return { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } };
      current = { ...current, ...(body as object), eTag: '7' };
      return { body: current };
    });
    openAs('/suppliers/s1', { permissions: manage });
    await userEvent.click(await screen.findByRole('button', { name: 'Edit the contact هاني سمير' }));
    current = { ...contact, jobTitle: 'مدير مبيعات', eTag: '6' };
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(dialog().getByLabelText('Job title')).toHaveValue('مدير مبيعات'));
    await userEvent.type(dialog().getByLabelText('Notes'), 'Mornings');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Mornings')).toBeInTheDocument();
  });
});
