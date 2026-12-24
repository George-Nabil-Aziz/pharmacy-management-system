import { useTranslation } from 'react-i18next';
import { formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { RegisterEntry } from './register';

export interface PrintedRegister {
  from: string;
  to: string;
  branchName: string;
  items: RegisterEntry[];
}

/** The register on A4 paper, or as a PDF with the print dialog of the browser. */
export function RegisterPaper({ register }: { register: PrintedRegister }) {
  const { t } = useTranslation('register');
  const format = useFormatSettings();
  const head = ['number', 'time', 'medicine', 'batch', 'quantity', 'balance', 'patient', 'prescriber', 'prescription', 'sale', 'pharmacist'] as const;
  return (
    <article aria-label={t('title')} className="print-area print-only">
      <h1 className="text-center text-[1.3em] font-bold">{t('title')}</h1>
      <p className="text-center">
        <bdi>{register.branchName}</bdi> · <bdi>{formatDate(register.from, format)}</bdi> – <bdi>{formatDate(register.to, format)}</bdi>
      </p>
      <p className="my-2 text-center font-bold">{t('pending')}</p>
      <table className="w-full border-collapse border-y border-current text-[0.7em]">
        <thead>
          <tr className="border-b border-current">
            {head.map((h) => (
              <th key={h} className="px-1 text-start">
                {t(h)}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {register.items.map((e) => (
            <tr key={e.id} className="break-inside-avoid border-b border-dotted border-current align-top">
              <td className="px-1">
                <bdi dir="ltr">{e.entryNumber}</bdi>
                {e.entryType === 'Reversal' && <> ({t('types.Reversal')})</>}
              </td>
              <td className="px-1">
                <bdi>{formatDateTime(e.occurredAt, format)}</bdi>
              </td>
              <td className="px-1">
                <bdi>{localName({ nameEn: e.medicineNameEn, nameAr: e.medicineNameAr }, format.language)}</bdi> <bdi>{e.strengthText}</bdi>
              </td>
              <td className="px-1">
                <bdi dir="ltr">{e.batchNumber}</bdi>
              </td>
              <td className="px-1">
                <bdi dir="ltr">{formatNumber(e.quantityBaseUnits, format)}</bdi>
              </td>
              <td className="px-1">{formatNumber(e.balanceAfterBaseUnits, format)}</td>
              <td className="px-1">
                <bdi>{e.patientName}</bdi>
              </td>
              <td className="px-1">
                <bdi>{e.prescriberName}</bdi> <bdi dir="ltr">{e.prescriberLicense}</bdi>
              </td>
              <td className="px-1">
                <bdi dir="ltr">{e.prescriptionNumber}</bdi>
              </td>
              <td className="px-1">
                <bdi dir="ltr">{e.saleNumber}</bdi>
              </td>
              <td className="px-1">
                <bdi>{e.pharmacistName}</bdi>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </article>
  );
}
