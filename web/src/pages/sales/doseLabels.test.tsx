import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import { continuations, splitText, type DoseLabel, type DoseLabelSheet } from './doseLabels';

stubApi();

const LABELS = '/branches/b1/sales/s1/dispensing-labels';
const amoxil: DoseLabel = {
  itemId: 'i1', medicineId: 'm1', medicineNameEn: 'Amoxil', medicineNameAr: 'أموكسيل', strengthText: '500 mg', insteadOf: null, dosage: 'كبسولة واحدة', frequency: 'كل 8 ساعات', route: 'Oral', instructions: 'بعد الأكل',
  quantityBaseUnits: 20, baseUnitNameEn: 'capsule', baseUnitNameAr: 'كبسولة', prescriptionNumber: 'CAI01-RX-2026-000001', patientName: 'منى عادل',
};
let sheet: Omit<DoseLabelSheet, 'language'>;

beforeEach(() => {
  sheet = {
    saleId: 's1', invoiceNumber: 'CAI01-INV-2026-000001', widthMm: 50, heightMm: 30, dispensedOn: '2026-12-29', branchNameAr: 'الفرع الرئيسي', branchNameEn: 'Main branch', branchPhone: '0223456789',
    labels: [amoxil, { ...amoxil, itemId: 'i2', medicineId: 'm2', medicineNameEn: 'Concor', medicineNameAr: null, strengthText: '5 mg', dosage: '1 tablet', frequency: 'once a day', instructions: null }],
  };
  api.on(`GET ${LABELS}`, ({ url }) => ({ body: { ...sheet, language: url.searchParams.get('lang') } }));
  vi.stubGlobal('print', vi.fn());
});

const start = (language: 'ar' | 'en' = 'en') => openAs('/b/b1/sales/s1/labels', { permissions: ['prescriptions.prescriptions.read', 'sales.sales.read'] }, language);
const labels = async (name = 'Dose labels') => [...(await screen.findByRole('region', { name })).querySelectorAll<HTMLElement>('.label')];

describe('dose labels', () => {
  // US-08-18-AC1, TS-08-102
  it('prints a label of 50 × 30 mm for each medicine, in both languages', async () => {
    start('ar');
    await labels('ملصقات الجرعات');
    expect(api.sent(`GET ${LABELS}`)[0].url.searchParams.get('lang')).toBe('ar'); // the language of the interface
    await userEvent.selectOptions(screen.getByLabelText('لغة الملصقات'), 'العربية والإنجليزية');
    await waitFor(async () => expect(await labels('ملصقات الجرعات')).toHaveLength(2));
    await waitFor(async () => expect((await labels('ملصقات الجرعات'))[0]).toHaveTextContent('By mouth'));
    const [first] = await labels('ملصقات الجرعات');
    expect([first.style.width, first.style.height]).toEqual(['50mm', '30mm']);
    for (const text of ['منى عادل', 'CAI01-RX-2026-000001', '29/12/2026', '20 كبسولة / 20 capsule', 'الفرع الرئيسي / Main branch', '0223456789']) expect(first).toHaveTextContent(text);
    const [arabic, english] = ['ar', 'en'].map((lang) => first.querySelector<HTMLElement>(`div[lang=${lang}]:not(.h-full)`)!);
    expect([arabic.dir, english.dir]).toEqual(['rtl', 'ltr']);
    expect(arabic).toHaveTextContent('أموكسيل 500 mgكبسولة واحدة · كل 8 ساعات · بالفم · بعد الأكل');
    expect(english).toHaveTextContent('Amoxil 500 mgكبسولة واحدة · كل 8 ساعات · By mouth · بعد الأكل'); // as registered: never translated
    await userEvent.click(screen.getByRole('button', { name: 'طباعة الملصقات' }));
    expect(window.print).toHaveBeenCalledOnce();
  });

  // US-08-18-AC2, TS-08-103
  it('shows a dash for a prescription without a patient', async () => {
    sheet = { ...sheet, labels: [{ ...amoxil, patientName: null }] };
    start();
    const [first] = await labels();
    expect(first).toHaveTextContent('Patient: —');
    expect(first).toHaveTextContent('Quantity: 20 capsule');
  });

  // US-08-18 edge case
  it('continues a long text on more labels, completely', async () => {
    const instructions = Array.from({ length: 80 }, (_, i) => `word${i}`).join(' ').slice(0, 500);
    sheet = { ...sheet, labels: [{ ...amoxil, instructions }] };
    start();
    const all = await labels();
    expect(all.length).toBeGreaterThan(2);
    expect(all[0]).toHaveTextContent('Continued on the next label');
    expect(all[1]).toHaveTextContent('منى عادل');
    expect(all[1]).toHaveTextContent(`1 of ${all.length - 1}`);
    const text = all.slice(1).map((l) => l.querySelector('p:last-child')!.textContent).join(' ');
    expect(text).toContain(instructions);
  });

  // US-08-16, US-08-18: the dose was written for another medicine
  it('asks to compare the dose of a substitute', async () => {
    sheet = { ...sheet, labels: [{ ...amoxil, insteadOf: { nameEn: 'Augmentin', nameAr: null, strengthText: '1 g' } }] };
    start();
    expect((await labels())[0]).toHaveTextContent('Amoxil 500 mg (instead of Augmentin 1 g)');
    expect(within(screen.getByRole('status')).getByText(/compare it before you hand out the labels/)).toBeInTheDocument();
  });

  // US-08-18-AC3
  it('says why a sale has no labels', async () => {
    api.on(`GET ${LABELS}`, () => ({ status: 422, body: { code: 'PRESCRIPTIONS.NO_DISPENSING_RECORDS' } }));
    start();
    expect(await screen.findByText(/Nothing of this sale was dispensed for a prescription/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Print the labels' })).not.toBeInTheDocument();
  });

  it('cuts between words, and a word that is too long itself', () => {
    expect(splitText('one two three', 7)).toEqual(['one two', 'three']);
    expect(splitText('abcdefghij', 4)).toEqual(['abcd', 'efgh', 'ij']);
    expect(splitText(' ', 4)).toEqual([]);
    expect(continuations([{ language: 'en', medicine: 'Amoxil', dose: '1 capsule' }])).toEqual([]);
  });
});
