import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetchBlob } from '../../api/files';
import { dayIn, formatDateTime, formatNumber } from '../../lib/format';
import { useCursorList } from '../../lib/useCursorList';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';

interface RegisterEntry {
  id: string;
  entryNumber: string;
  entryType: 'Dispensing' | 'Reversal';
  occurredAt: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  strengthText: string | null;
  batchNumber: string;
  quantityBaseUnits: number;
  balanceAfterBaseUnits: number;
  patientName: string;
  prescriberName: string;
  prescriberLicense: string | null;
  prescriptionNumber: string;
  saleNumber: string;
  pharmacistName: string;
}

/** The register of controlled medicines of a branch (US-08-15). Every answer names patients, so the server logs it. */
export function RegisterPage() {
  const { t } = useTranslation('register');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicines = useMedicineChoices();
  const { get, set } = useUrlFilters();
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const filters = { from: get('from') || dayIn(format.timeZone, -30), to: get('to') || dayIn(format.timeZone), medicineId: get('medicineId') };
  const path = `/branches/${branchId}/controlled-register`;
  const entries = useCursorList<RegisterEntry>([['branch', branchId], 'controlled-register'], path, filters);

  const save = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const file = await apiFetchBlob(`${path}/exports`, { format: 'csv', from: filters.from, to: filters.to, medicineId: filters.medicineId || null, lang: format.language });
      const address = URL.createObjectURL(file);
      const link = document.createElement('a');
      link.href = address;
      link.download = `controlled-register_${filters.from}_${filters.to}.csv`;
      link.click();
      URL.revokeObjectURL(address);
    } catch (error) {
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };
  return (
    <>
      <PageHeader title={t('title')}>
        <Button variant="secondary" busy={busy} onClick={() => void save()}>
          {t('export')}
        </Button>
      </PageHeader>
      <div className="mb-4 space-y-3">
        <Alert>{t('pending')}</Alert>
        <ErrorAlert error={failure} />
      </div>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-3">
        <TextField label={t('from')} type="date" max={filters.to} value={filters.from} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" min={filters.from} value={filters.to} onChange={(e) => set({ to: e.target.value })} />
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
      </div>
      <QueryView query={entries}>
        {(rows) => (
          <DataTable
            caption={t('title')}
            rows={rows}
            empty={t('empty')}
            columns={[
              { header: t('number'), cell: (e) => <bdi dir="ltr">{e.entryNumber}</bdi> },
              { header: t('time'), cell: (e) => <bdi>{formatDateTime(e.occurredAt, format)}</bdi> },
              { header: t('type'), cell: (e) => t(`types.${e.entryType}`) },
              {
                header: t('medicine'),
                cell: (e) => (
                  <>
                    <MedicineName medicine={{ tradeNameEn: e.medicineNameEn, tradeNameAr: e.medicineNameAr }} />
                    <bdi className="text-sm">{e.strengthText}</bdi>
                  </>
                ),
              },
              { header: t('batch'), cell: (e) => <bdi dir="ltr">{e.batchNumber}</bdi> },
              { header: t('quantity'), numeric: true, cell: (e) => <bdi dir="ltr">{formatNumber(e.quantityBaseUnits, format)}</bdi> },
              { header: t('balance'), numeric: true, cell: (e) => formatNumber(e.balanceAfterBaseUnits, format) },
              { header: t('patient'), cell: (e) => <bdi>{e.patientName}</bdi> },
              {
                header: t('prescriber'),
                cell: (e) => (
                  <>
                    <bdi>{e.prescriberName}</bdi> {e.prescriberLicense && <bdi dir="ltr">({e.prescriberLicense})</bdi>}
                  </>
                ),
              },
              { header: t('prescription'), cell: (e) => <bdi dir="ltr">{e.prescriptionNumber}</bdi> },
              { header: t('sale'), cell: (e) => <bdi dir="ltr">{e.saleNumber}</bdi> },
              { header: t('pharmacist'), cell: (e) => <bdi>{e.pharmacistName}</bdi> },
            ]}
          />
        )}
      </QueryView>
      <LoadMore query={entries} />
    </>
  );
}
