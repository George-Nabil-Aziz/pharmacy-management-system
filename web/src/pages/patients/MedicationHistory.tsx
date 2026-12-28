import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCan } from '../../auth/session';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { CheckboxField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { NumberLink } from './NumberLink';
import { useMedicalData } from './useMedicalData';

interface MedicationLine {
  id: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  quantityBaseUnits: number;
  /** Not hidden when everything was returned. */
  returnedQuantityBaseUnits: number;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  date: string;
  branchId: string;
  branchName: string | null;
  saleId: string;
  saleNumber: string;
  isVoided: boolean;
  prescriptionId: string | null;
  prescriptionNumber: string | null;
}

/** The medicines a patient bought in all branches (US-07-10). It comes from the sales and cannot be changed here. */
export function MedicationHistory({ patientId }: { patientId: string }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const [canOpenSales, canOpenPrescriptions] = [useCan('sales.sales.read'), useCan('prescriptions.prescriptions.read')];
  const [page, setPage] = useState(1);
  const [includeVoided, setIncludeVoided] = useState(false);
  const history = useMedicalData<Page<MedicationLine>>(patientId, 'medication-history', { page, pageSize: 20, includeVoided: includeVoided ? 'true' : '' });
  return (
    <Section title={t('history.medications')}>
      <div className="mb-3">
        <CheckboxField
          label={t('history.includeVoided')}
          checked={includeVoided}
          onChange={(e) => {
            setIncludeVoided(e.target.checked);
            setPage(1);
          }}
        />
      </div>
      <QueryView query={history}>
        {(rows) => (
          <>
            <DataTable
              caption={t('history.medications')}
              rows={rows.items}
              empty={t('history.noMedications')}
              columns={[
                { header: t('date'), cell: (l) => <bdi>{formatDate(l.date, format)}</bdi> },
                { header: t('history.medicine'), cell: (l) => <MedicineName medicine={{ tradeNameEn: l.medicineNameEn, tradeNameAr: l.medicineNameAr }} /> },
                {
                  header: t('history.quantity'),
                  cell: (l) => (
                    <>
                      <bdi>{formatNumber(l.quantityBaseUnits, format)}</bdi> <bdi>{localName({ nameAr: l.baseUnitNameAr, nameEn: l.baseUnitNameEn }, format.language)}</bdi>
                      {l.returnedQuantityBaseUnits > 0 && <span className="block text-sm text-muted">{t('history.returned', { quantity: formatNumber(l.returnedQuantityBaseUnits, format) })}</span>}
                      {l.isVoided && (
                        <span className="ms-2">
                          <Badge tone="danger">{t('history.voided')}</Badge>
                        </span>
                      )}
                    </>
                  ),
                },
                { header: t('history.sale'), cell: (l) => <NumberLink to={canOpenSales ? `/b/${l.branchId}/sales/${l.saleId}` : null} number={l.saleNumber} /> },
                {
                  header: t('history.prescription'),
                  cell: (l) => l.prescriptionNumber && <NumberLink to={canOpenPrescriptions && l.prescriptionId ? `/b/${l.branchId}/prescriptions/${l.prescriptionId}` : null} number={l.prescriptionNumber} />,
                },
                { header: t('history.branch'), cell: (l) => <bdi>{l.branchName}</bdi> },
              ]}
            />
            <Pagination page={rows} onPage={setPage} />
          </>
        )}
      </QueryView>
    </Section>
  );
}
