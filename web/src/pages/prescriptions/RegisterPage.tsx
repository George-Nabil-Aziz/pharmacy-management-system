import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { apiFetchBlob } from '../../api/files';
import { useSession } from '../../auth/session';
import { dayIn, formatDateTime, formatNumber } from '../../lib/format';
import { printPage } from '../../lib/print';
import { saveFile } from '../../lib/saveFile';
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
import type { RegisterEntry } from './register';
import { RegisterPaper, type PrintedRegister } from './RegisterPaper';

/** The register of controlled medicines of a branch (US-08-15). Every answer names patients, so the server logs it. */
export function RegisterPage() {
  const { t } = useTranslation('register');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicines = useMedicineChoices();
  const { get, set } = useUrlFilters();
  const branchName = useSession((s) => s.me!.branches.find((b) => b.id === branchId)?.name ?? '');
  const [printed, setPrinted] = useState<PrintedRegister | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const filters = { from: get('from') || dayIn(format.timeZone, -30), to: get('to') || dayIn(format.timeZone), medicineId: get('medicineId') };
  const path = `/branches/${branchId}/controlled-register`;
  const entries = useCursorList<RegisterEntry>([['branch', branchId], 'controlled-register'], path, filters);

  /** Both take the whole period, not only the rows on the screen, and both are audited. */
  const take = async (kind: 'csv' | 'pdf') => {
    const body = { format: kind, from: filters.from, to: filters.to, medicineId: filters.medicineId || null, lang: format.language };
    setBusy(true);
    setFailure(null);
    try {
      if (kind === 'csv') saveFile(await apiFetchBlob(`${path}/exports`, body), `controlled-register_${filters.from}_${filters.to}.csv`);
      else setPrinted({ from: filters.from, to: filters.to, branchName, items: (await apiFetch<{ items: RegisterEntry[] }>(`${path}/exports`, { method: 'POST', body })).items });
    } catch (error) {
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };
  useEffect(() => {
    if (printed) printPage('A4');
  }, [printed]);
  return (
    <>
      <div className="print:hidden">
      <PageHeader title={t('title')}>
        <Button variant="secondary" busy={busy} onClick={() => void take('pdf')}>
          {t('print')}
        </Button>
        <Button variant="secondary" busy={busy} onClick={() => void take('csv')}>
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
      </div>
      {printed && <RegisterPaper register={printed} />}
    </>
  );
}
