import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Category, Medicine, TaxCategory } from './catalog';

stubApi();

const medicine: Medicine = {
  id: 'm1', code: 'MED-000001', tradeNameEn: 'Panadol Extra', tradeNameAr: 'بنادول إكسترا', genericName: 'Paracetamol', strengthText: '500 mg', categoryId: 'c2', category: { en: 'Painkillers', ar: 'مسكنات' },
  manufacturerId: 'mf1', manufacturer: { en: 'GSK', ar: null }, dosageFormId: 'f1', dosageForm: { en: 'Tablet', ar: 'قرص' }, taxCategoryId: 't1', taxCategory: { en: 'Default', ar: 'افتراضي' }, taxRatePercent: 14,
  ingredients: [{ activeIngredientId: 'i1', nameEn: 'Paracetamol', nameAr: 'باراسيتامول', strengthValue: 500, strengthUnit: 'mg' }],
  barcodes: [{ id: 'bc1', code: '6221155020103', format: 'Gtin', isPrimary: true }], packSize: 20, baseUnitNameEn: 'tablet', baseUnitNameAr: 'قرص', allowSplitPack: true, packDescription: null,
  descriptionEn: null, descriptionAr: null, prescriptionClass: 'OTC', defaultMinStock: 40, storageCondition: 'RoomTemperature', protectFromLight: false, storageInstructionsEn: null, storageInstructionsAr: null,
  price: { packPrice: 45.5, baseUnitPrice: null, effectiveBaseUnitPrice: 2.275 }, branchPrices: [], status: 'Active', deactivatedAt: null, deactivationReason: null,
};
const category = (id: string, nameEn: string, level: number, children: Category[] = []): Category => ({ id, nameEn, nameAr: null, isActive: true, etag: `e-${id}`, level, sortOrder: 0, children });
const tree = [category('c1', 'Medicines', 1, [category('c2', 'Painkillers', 2)])];
const tax = (id: string, code: string, isDefault: boolean): TaxCategory => ({ id, code, nameEn: code, nameAr: null, isActive: true, etag: `e-${id}`, ratePercent: 14, requiresReview: false, isDefault });

const read = ['catalog.medicines.read'];
const pharmacist = [...read, 'catalog.medicines.create', 'catalog.medicines.update', 'catalog.medicines.classify'];
const manager = { allBranches: true, permissions: [...read, 'catalog.medicines.create', 'catalog.medicines.update', 'catalog.medicines.deactivate', 'catalog.prices.update', 'catalog.reference-data.manage'] };

function serve(m: Medicine = medicine, settings: { key: string; value: unknown }[] = []) {
  const { manufacturer, dosageForm, ...rest } = m;
  const page = { items: [{ ...rest, manufacturer, dosageForm, primaryBarcode: '6221155020103' }], page: 1, pageSize: 25, totalCount: 60 };
  api.on('GET /settings/organization', () => ({ body: { items: settings } }));
  api.on('GET /catalog/medicines', () => ({ body: page }));
  api.on('GET /catalog/medicines/search', () => ({ body: { items: page.items } }));
  api.on('GET /catalog/medicines/m1', () => ({ body: m, etag: '1' }));
  api.on('GET /catalog/medicines/m1/alternatives', () => ({ body: { items: [], disclaimer: '' } }));
  api.on('GET /catalog/medicines/m1/price-history', () => ({ body: { items: [], page: 1, pageSize: 10, totalCount: 0 } }));
  api.on('GET /catalog/categories/tree', () => ({ body: tree }));
  api.on('GET /catalog/dosage-forms', () => ({ body: { items: [{ id: 'f1', nameEn: 'Tablet', nameAr: 'قرص', isActive: true, etag: 'x' }], page: 1, pageSize: 100, totalCount: 1 } }));
  api.on('GET /catalog/tax-categories', () => ({ body: { items: [tax('t1', 'VAT14', true), tax('t2', 'EXEMPT', false)] } }));
  api.on('GET /catalog/active-ingredients', () => ({ body: { items: [{ id: 'i1', nameEn: 'Paracetamol', nameAr: 'باراسيتامول', isActive: true, etag: 'x' }], page: 1, pageSize: 20, totalCount: 1 } }));
}

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));

describe('medicine list', () => {
  it('filters on the server, and searches with the ranked search', async () => {
    serve();
    openAs('/catalog/medicines', { permissions: read });
    expect(await screen.findByRole('link', { name: 'Panadol Extra' })).toHaveAttribute('href', '/catalog/medicines/m1');
    expect(screen.queryByRole('link', { name: 'Add a medicine' })).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('option', { name: 'Medicines › Painkillers' })).toBeInTheDocument());
    await userEvent.selectOptions(screen.getByLabelText('Category'), 'Medicines › Painkillers');
    await userEvent.selectOptions(screen.getByLabelText('Classification'), 'Controlled');
    await waitFor(() => expect(api.sent('GET /catalog/medicines').at(-1)?.url.search).toBe('?categoryId=c2&prescriptionClass=Controlled'));

    await userEvent.type(screen.getByLabelText(/^Search by name/), 'بنادول');
    await waitFor(() => expect(api.sent('GET /catalog/medicines/search').at(-1)?.url.searchParams.get('q')).toBe('بنادول'));
    expect(screen.queryByLabelText('Category')).not.toBeInTheDocument(); // the search has no filters
  });

  it('shows first the name the organization chose', async () => {
    serve(medicine, [{ key: 'MedicineNameDisplay', value: 'UiLanguagePrimary' }]);
    openAs('/catalog/medicines', { permissions: read }, 'ar');
    expect(await screen.findByRole('link', { name: 'بنادول إكسترا' })).toBeInTheDocument();
    expect(screen.getByText('Panadol Extra')).toBeInTheDocument();
  });
});

describe('medicines as a file', () => {
  it('uses the filters of the list, and tells when the file is made in the background', async () => {
    serve();
    const save = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    URL.createObjectURL = () => 'blob:x';
    URL.revokeObjectURL = () => {};
    let status = 200;
    api.on('POST /catalog/medicines/export', () => ({ status, body: {} }));
    openAs('/catalog/medicines?prescriptionClass=Controlled&page=2', { permissions: [...read, 'catalog.medicines.export'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Save the list as a file' }));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(Object.fromEntries(api.sent('POST /catalog/medicines/export')[0].url.searchParams)).toEqual({ format: 'csv', prescriptionClass: 'Controlled' });
    expect(screen.queryByRole('link', { name: 'Open my files' })).not.toBeInTheDocument();
    status = 202;
    await userEvent.click(button('Save the list as a file'));
    expect(await screen.findByRole('link', { name: 'Open my files' })).toHaveAttribute('href', '/exports');
    expect(save).toHaveBeenCalledTimes(1);
    save.mockRestore();
  });

  it('is not offered without the permission', async () => {
    serve();
    openAs('/catalog/medicines', { permissions: read });
    await screen.findByRole('link', { name: 'Panadol Extra' });
    expect(screen.queryByRole('button', { name: 'Save the list as a file' })).not.toBeInTheDocument();
  });
});

describe('new medicine', () => {
  const fill = async () => {
    await userEvent.type(await screen.findByLabelText('Trade name in English'), 'Panadol Extra');
    await userEvent.selectOptions(screen.getByLabelText('Category'), 'Medicines › Painkillers');
    await userEvent.selectOptions(screen.getByLabelText('Dosage form'), 'Tablet');
    await userEvent.type(screen.getByLabelText('Units in a pack'), '٢٠');
    await userEvent.type(screen.getByLabelText('Name of the unit in English'), 'tablet');
    await userEvent.type(screen.getByLabelText('Pack price (EGP)'), '٤٥٫٥');
  };

  it('is sent with its composition, and a possible duplicate only after confirming', async () => {
    serve();
    api.on('POST /catalog/medicines', ({ body }) =>
      (body as { confirmDuplicate: boolean }).confirmDuplicate
        ? { status: 201, body: medicine }
        : { status: 409, body: { code: 'CATALOG.POSSIBLE_DUPLICATE', matches: [{ id: 'm9', code: 'MED-000009', tradeNameEn: 'Panadol Extra' }] } });
    openAs('/catalog/medicines/new', { permissions: pharmacist });
    await fill();
    await userEvent.click(button('Add an active ingredient'));
    await userEvent.type(screen.getByRole('combobox', { name: 'Active ingredient' }), 'para');
    await screen.findByRole('option', { name: 'Paracetamol' });
    await userEvent.keyboard('{Enter}'); // picks it, and does not send the form
    expect(screen.getByRole('combobox', { name: 'Active ingredient' })).toHaveValue('Paracetamol');
    await userEvent.type(screen.getByLabelText('Strength'), '500');
    await userEvent.click(button('Add the medicine'));

    expect(await screen.findByRole('link', { name: /Panadol Extra \(MED-000009\)/ })).toHaveAttribute('target', '_blank');
    await userEvent.click(button('It is another medicine, add it'));
    expect(await screen.findByText('The medicine was added.')).toBeInTheDocument();
    const sent = api.sent('POST /catalog/medicines');
    expect(sent.map((r) => (r.body as { confirmDuplicate: boolean }).confirmDuplicate)).toEqual([false, true]);
    expect(sent[0].body).toMatchObject({
      tradeNameEn: 'Panadol Extra', categoryId: 'c2', packSize: 20, taxCategoryId: null, defaultMinStock: null, prescriptionClass: 'PrescriptionOnly', barcodes: [],
      price: { packPrice: '45.5', baseUnitPrice: null }, ingredients: [{ activeIngredientId: 'i1', strengthValue: '500', strengthUnit: 'mg', sortOrder: 0 }],
    });
  });

  it('checks the fields, then puts the refusals of the server under them, also inside rows', async () => {
    serve();
    api.on('POST /catalog/medicines', () => ({
      status: 400,
      body: { code: 'COMMON.VALIDATION_FAILED', errors: { 'barcodes[0].code': ['CATALOG.BARCODE_INVALID_CHECKSUM'], 'ingredients[0].activeIngredientId': ['CATALOG.REFERENCE_DATA_INACTIVE'], 'price.packPrice': ['CATALOG.PRICE_INVALID'] } },
    }));
    openAs('/catalog/medicines/new', { permissions: [...read, 'catalog.medicines.create'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Add the medicine' }));
    expect(await screen.findAllByText('This field is required.')).toHaveLength(6);
    expect(api.sent('POST /catalog/medicines')).toHaveLength(0);
    expect(screen.queryByLabelText('Classification')).not.toBeInTheDocument(); // may not classify

    await fill();
    await userEvent.type(screen.getByLabelText('Barcode (optional)'), '6221155020104');
    await userEvent.click(button('Add an active ingredient'));
    await userEvent.click(screen.getByRole('combobox', { name: 'Active ingredient' }));
    await userEvent.click(await screen.findByRole('option', { name: 'Paracetamol' }));
    await userEvent.type(screen.getByLabelText('Strength'), '1');
    await userEvent.click(button('Add the medicine'));
    await waitFor(() => expect(screen.getByLabelText('Barcode (optional)')).toHaveAccessibleDescription(/The barcode is not correct/));
    expect(screen.getByRole('combobox', { name: 'Active ingredient' })).toHaveAccessibleDescription(/This entry is inactive/);
    expect(screen.getByLabelText('Pack price (EGP)')).toHaveAccessibleDescription(/Enter a price above zero/);
  });
});

describe('medicine page', () => {
  it('offers what the permissions allow', async () => {
    serve();
    const { unmount } = openAs('/catalog/medicines/m1', { permissions: pharmacist });
    await screen.findByRole('heading', { name: 'Panadol Extra' });
    for (const name of ['Edit the composition', 'Change the classification', 'Add a barcode']) expect(button(name)).toBeInTheDocument();
    for (const name of ['Change the price', 'Deactivate', 'Delete']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
    unmount();

    // The price of the organization belongs to users of all branches; the price of a branch does not.
    openAs('/catalog/medicines/m1', { ...manager, allBranches: false });
    expect(await screen.findByRole('button', { name: /^Set a price for the branch/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Change the price' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Change the classification' })).not.toBeInTheDocument();
  });

  it('asks again before a large price change, and again when the price is typed anew', async () => {
    serve();
    api.on('PUT /catalog/medicines/m1/price', ({ body }) => {
      const { packPrice, confirmLargeChange } = body as { packPrice: string; confirmLargeChange: boolean };
      return confirmLargeChange ? { body: { ...medicine, price: { ...medicine.price, packPrice: Number(packPrice) } }, etag: '2' } : { status: 422, body: { code: 'CATALOG.PRICE_CHANGE_CONFIRMATION_REQUIRED' } };
    });
    openAs('/catalog/medicines/m1', manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Change the price' }));
    const price = dialog().getByLabelText('Pack price (EGP)');
    expect(price).toHaveValue('45.5');
    await userEvent.clear(price);
    await userEvent.type(price, '455');
    await userEvent.type(dialog().getByLabelText('Reason'), 'New list');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/This is a large change/)).toHaveTextContent(/45\.50 to .*455\.00/);

    await userEvent.type(price, '0');
    expect(dialog().queryByText(/This is a large change/)).not.toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Confirm the new price' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    const sent = api.sent('PUT /catalog/medicines/m1/price');
    expect(sent.map((r) => r.body)).toMatchObject([
      { packPrice: '455', confirmLargeChange: false },
      { packPrice: '4550', confirmLargeChange: false },
      { packPrice: '4550', baseUnitPrice: null, reason: 'New list', confirmLargeChange: true },
    ]);
    expect(sent[0].headers.get('If-Match')).toBe('1');
  });

  it('warns before it deactivates a medicine that is in stock, in Arabic', async () => {
    serve();
    api.on('POST /catalog/medicines/m1/deactivate', ({ body }) =>
      (body as { acknowledgeStock: boolean }).acknowledgeStock
        ? { body: { ...medicine, status: 'Inactive', deactivatedAt: '2026-12-24T08:00:00Z', deactivationReason: 'سحب من السوق' }, etag: '2' }
        : { status: 409, body: { code: 'CATALOG.MEDICINE_HAS_STOCK' } });
    openAs('/catalog/medicines/m1', manager, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'إيقاف' }));
    await userEvent.type(dialog().getByLabelText('السبب'), 'سحب من السوق');
    await userEvent.click(dialog().getByRole('button', { name: 'إيقاف' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'إيقاف رغم وجود رصيد' }));
    expect(await screen.findByText('سحب من السوق')).toBeInTheDocument();
    expect(button('إعادة التفعيل')).toBeInTheDocument();
  });

  // US-03-17-AC1, AC3
  it('generates a barcode after a question, and shows why there is none', async () => {
    serve();
    let full = true;
    api.on('POST /catalog/medicines/m1/barcodes/generate', () => (full ? { status: 422, body: { code: 'CATALOG.BARCODE_LIMIT_EXCEEDED' } } : { status: 201, body: {} }));
    openAs('/catalog/medicines/m1', { permissions: pharmacist });
    await userEvent.click(await screen.findByRole('button', { name: 'Generate a barcode' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Generate a barcode' }));
    expect(await dialog().findByRole('alert')).toHaveTextContent('A medicine can have at most 10 barcodes.');
    full = false;
    api.on('GET /catalog/medicines/m1', () => ({ body: { ...medicine, barcodes: [{ id: 'bc2', code: '2000000000015', format: 'Internal', isPrimary: true }] }, etag: '2' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Generate a barcode' }));
    expect(await screen.findByText('2000000000015')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('names the medicine that has the barcode already', async () => {
    serve();
    api.on('POST /catalog/medicines/m1/barcodes', () => ({ status: 409, body: { code: 'CATALOG.BARCODE_DUPLICATE', conflictingMedicineId: 'm9', conflictingMedicineCode: 'MED-000009' } }));
    openAs('/catalog/medicines/m1', { permissions: pharmacist });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a barcode' }));
    await userEvent.type(dialog().getByLabelText('Barcode'), '6221155020103');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByRole('link', { name: /MED-000009/ })).toHaveAttribute('href', '/catalog/medicines/m9');
  });

  it('edits the details on the version that was read, and reloads after a change by somebody else', async () => {
    serve();
    let etag = '1';
    api.on('GET /catalog/medicines/m1', () => ({ body: { ...medicine, genericName: etag === '1' ? 'Paracetamol' : 'Acetaminophen' }, etag }));
    api.on('PUT /catalog/medicines/m1', ({ headers }) => (headers.get('If-Match') === '2' ? { body: medicine, etag: '3' } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    openAs('/catalog/medicines/m1/edit', { permissions: pharmacist });
    expect(await screen.findByLabelText('Category')).toHaveValue('c2');
    expect(screen.getByLabelText('Manufacturer')).toHaveValue('GSK');
    etag = '2';
    await userEvent.click(button('Save'));
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.getByLabelText('Generic name')).toHaveValue('Acetaminophen'));
    await userEvent.clear(screen.getByLabelText('Manufacturer'));
    await userEvent.click(button('Save'));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(api.sent('PUT /catalog/medicines/m1').at(-1)?.body).toMatchObject({ manufacturerId: null, taxCategoryId: 't1', packSize: 20, defaultMinStock: 40 });
  });
});

describe('alternatives of a medicine', () => {
  const other = { ...medicine, id: 'm2', tradeNameEn: 'Adol Extra', tradeNameAr: null, primaryBarcode: null };
  const list = 'GET /catalog/medicines/m1/alternatives';

  it('are linked from a suggestion, both ways, and unlinked', async () => {
    serve();
    let linked: unknown[] = [];
    api.on(list, () => ({ body: { items: linked, disclaimer: '' } }));
    api.on('GET /catalog/medicines/m1/alternative-suggestions', () => ({ body: { items: linked.length > 0 ? [] : [other], disclaimer: '' } }));
    api.on('POST /catalog/medicines/m1/alternatives', () => {
      linked = [{ medicine: other, note: 'Same company', isMutual: true }];
      return { status: 201, body: { items: linked, disclaimer: '' } };
    });
    api.on('DELETE /catalog/medicines/m1/alternatives/m2', () => ({ status: 204 }));
    openAs('/catalog/medicines/m1', { permissions: pharmacist });
    expect(await screen.findByText('No alternatives are linked.')).toBeInTheDocument();
    expect(screen.getByText(/the pharmacist decides/)).toBeInTheDocument();
    expect(api.sent('GET /catalog/medicines/m1/alternative-suggestions')).toHaveLength(0);
    await userEvent.click(button('Show medicines with the same composition'));
    await userEvent.click(await screen.findByRole('button', { name: 'Link Adol Extra' }));
    await userEvent.type(dialog().getByLabelText('Note'), 'Same company');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent('POST /catalog/medicines/m1/alternatives')[0].body).toEqual({ alternativeMedicineId: 'm2', bidirectional: true, note: 'Same company' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Unlink Adol Extra' }));
    expect(dialog().getByText(/both directions/)).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Unlink' }));
    await waitFor(() => expect(api.sent('DELETE /catalog/medicines/m1/alternatives/m2')[0].url.searchParams.get('bidirectional')).toBe('true'));
  });

  it('can only be read without the permission', async () => {
    serve();
    api.on(list, () => ({ body: { items: [{ medicine: other, note: null, isMutual: false }], disclaimer: '' } }));
    openAs('/catalog/medicines/m1', { permissions: read }, 'ar');
    expect(await screen.findByRole('link', { name: 'Adol Extra' })).toHaveAttribute('href', '/catalog/medicines/m2');
    expect(screen.queryByRole('button', { name: /ربط/ })).not.toBeInTheDocument();
  });
});

describe('reference data', () => {
  it('adds a category below another one and refuses with the reason of the server', async () => {
    serve();
    api.on('POST /catalog/categories', () => ({ status: 201, body: {} }));
    api.on('POST /catalog/categories/c1/deactivate', () => ({ status: 409, body: { code: 'CATALOG.CATEGORY_HAS_ACTIVE_CHILDREN' } }));
    openAs('/catalog/reference-data/categories', manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Add a category below Painkillers' }));
    expect(dialog().getByLabelText('Under category')).toHaveValue('c2');
    await userEvent.type(dialog().getByLabelText('Name in English'), 'Tablets');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent('POST /catalog/categories')[0].body).toEqual({ nameAr: '', nameEn: 'Tablets', parentId: 'c2', sortOrder: 0 });

    await userEvent.click(button('Deactivate: Medicines'));
    await userEvent.click(dialog().getByRole('button', { name: 'Deactivate' }));
    expect(await dialog().findByRole('alert')).toHaveTextContent('Deactivate the categories below it first.');
  });

  it('lets only those who manage the organization settings choose the default tax category', async () => {
    serve();
    api.on('POST /catalog/tax-categories/t2/set-default', () => ({ body: {} }));
    const { unmount } = openAs('/catalog/reference-data/tax-categories', manager);
    await screen.findByText('Default');
    expect(screen.queryByRole('button', { name: /^Make default/ })).not.toBeInTheDocument();
    unmount();

    openAs('/catalog/reference-data/tax-categories', { permissions: [...read, 'settings.organization.manage'] }, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'جعلها الافتراضية: EXEMPT' }));
    await userEvent.click(dialog().getByRole('button', { name: 'جعلها الافتراضية' }));
    await waitFor(() => expect(api.sent('POST /catalog/tax-categories/t2/set-default')).toHaveLength(1));
    expect(screen.queryByRole('button', { name: 'إيقاف: VAT14' })).not.toBeInTheDocument(); // the default one
  });
});
