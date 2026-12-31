import { useMutation } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams, useSearchParams } from 'react-router';
import { apiFetch, hasCode } from '../../api/client';
import { toWesternDigits } from '../../lib/format';
import { printLabels, type LabelSize } from '../../lib/print';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { DataTable } from '../../ui/DataTable';
import { control, SelectField } from '../../ui/Field';
import { LabelSheet } from '../../ui/LabelSheet';
import { PageHeader } from '../../ui/PageHeader';
import type { LocalizedName } from './catalog';
import { ShelfLabel } from './ShelfLabel';
import { useMedicineChoices } from './useMedicineChoices';

const SIZES = { '38x25': { widthMm: 38, heightMm: 25 }, '50x30': { widthMm: 50, heightMm: 30 } } satisfies Record<string, LabelSize>;
type Template = keyof typeof SIZES;

export interface ShelfLabelData {
  medicineId: string;
  copies: number;
  tradeNameEn: string;
  tradeNameAr: string | null;
  strengthText: string | null;
  dosageForm: LocalizedName;
  packPrice: number;
  barcode: string | null;
}

export interface ShelfLabelSheetData {
  template: Template;
  printDate: string;
  labels: ShelfLabelData[];
}

type Row = Choice & { copies: string };

/** Chooses medicines, shows their labels with the price of the branch as the server knows it now, and prints them (US-03-18). */
export function ShelfLabelsPage() {
  const { t } = useTranslation('labels');
  const { branchId } = useParams() as { branchId: string };
  const [query] = useSearchParams();
  const choices = useMedicineChoices();
  const [rows, setRows] = useState<Row[]>([]);
  const [template, setTemplate] = useState<Template>('50x30');
  const sheet = useMutation({
    mutationFn: () =>
      apiFetch<ShelfLabelSheetData>(`/branches/${branchId}/catalog/shelf-labels`, {
        method: 'POST',
        body: { template, items: rows.map((r) => ({ medicineId: r.id, copies: Number(toWesternDigits(r.copies)) || 0 })) },
      }),
  });
  /** Labels on the screen that are not what was chosen would be printed by mistake. */
  const change = (next: Row[]) => {
    sheet.reset();
    setRows(next);
  };

  // The page of a medicine opens this one with its id.
  const wanted = query.get('medicine');
  const asked = useRef(false);
  useEffect(() => {
    if (!wanted || asked.current) return;
    asked.current = true;
    void choices.load(wanted).then((label) => setRows((now) => (now.some((r) => r.id === wanted) ? now : [...now, { id: wanted, label, copies: '1' }])), () => undefined);
  }, [wanted, choices]);

  const refused = hasCode(sheet.error, 'CATALOG.MEDICINE_INACTIVE') ? (sheet.error.extensions.medicineIds as string[]) : [];
  const inactive = rows.filter((r) => refused.includes(r.id));
  const withoutBarcode = sheet.data?.labels.filter((l) => !l.barcode) ?? [];
  return (
    <>
      <div className="space-y-6 print:hidden">
        <PageHeader title={t('title')} description={t('help')} />
        <div className="grid max-w-3xl items-start gap-4 sm:grid-cols-2">
          <Combobox label={t('addMedicine')} {...choices} value={null} onChange={(m) => m && !rows.some((r) => r.id === m.id) && change([...rows, { ...m, copies: '1' }])} />
          <SelectField
            label={t('size')}
            value={template}
            onChange={(e) => {
              sheet.reset();
              setTemplate(e.target.value as Template);
            }}
          >
            {Object.keys(SIZES).map((size) => (
              <option key={size} value={size}>
                {t(`sizes.${size}`)}
              </option>
            ))}
          </SelectField>
        </div>
        <DataTable
          caption={t('chosen')}
          rows={rows}
          empty={t('empty')}
          columns={[
            { header: t('medicine'), cell: (r) => <bdi>{r.label}</bdi> },
            {
              header: t('copies'),
              cell: (r) => (
                <div className="w-24">
                  <input
                    aria-label={t('copiesOf', { name: r.label })}
                    inputMode="numeric"
                    maxLength={3}
                    className={control}
                    value={r.copies}
                    onChange={(e) => change(rows.map((x) => (x.id === r.id ? { ...x, copies: e.target.value } : x)))}
                  />
                </div>
              ),
            },
            {
              header: t('common:actions'),
              cell: (r) => (
                <Button variant="quiet" aria-label={t('removeOne', { name: r.label })} onClick={() => change(rows.filter((x) => x.id !== r.id))}>
                  {t('remove')}
                </Button>
              ),
            },
          ]}
        />
        <ErrorAlert error={sheet.error} />
        {inactive.length > 0 && <Alert tone="warning">{t('inactive', { names: inactive.map((r) => r.label).join('، ') })}</Alert>}
        {withoutBarcode.length > 0 && <Alert tone="warning">{t('withoutBarcode', { names: withoutBarcode.map((l) => l.tradeNameEn).join('، ') })}</Alert>}
        <div className="flex flex-wrap items-center gap-3">
          <Button variant={sheet.data ? 'secondary' : 'primary'} busy={sheet.isPending} disabled={rows.length === 0} onClick={() => sheet.mutate()}>
            {t('show')}
          </Button>
          {sheet.data && <Button onClick={() => printLabels(SIZES[sheet.data.template])}>{t('print', { count: sheet.data.labels.reduce((sum, l) => sum + l.copies, 0) })}</Button>}
        </div>
        {sheet.data && <p className="text-sm text-muted">{t('printHelp')}</p>}
      </div>
      {sheet.data && (
        <div className="mt-6 print:mt-0">
          <LabelSheet
            title={t('preview')}
            size={SIZES[sheet.data.template]}
            labels={sheet.data.labels.map((label) => ({ id: label.medicineId, copies: label.copies, content: <ShelfLabel label={label} size={SIZES[sheet.data.template]} printDate={sheet.data.printDate} /> }))}
          />
        </div>
      )}
    </>
  );
}
