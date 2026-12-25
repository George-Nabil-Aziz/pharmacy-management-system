import { useTranslation } from 'react-i18next';
import { formatAmount, formatDateTime, formatMoney, formatNumber, medicineNames } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { PaperHeader, PaperRow } from '../sales/PaperParts';
import type { ReturnReceipt } from './returns';

/** The receipt of a completed return, in the language that was asked for. */
export function ReturnPaper({ receipt }: { receipt: ReturnReceipt }) {
  const { i18n } = useTranslation();
  const { return: done, language, copyNumber } = receipt;
  const t = i18n.getFixedT(language, 'invoice');
  const format = { ...useFormatSettings(), language, timeZone: receipt.timeZone };
  const display = useOrganizationSetting<'EnglishPrimary' | 'UiLanguagePrimary'>('MedicineNameDisplay', 'EnglishPrimary');
  return (
    <article dir={language === 'ar' ? 'rtl' : 'ltr'} lang={language} aria-label={t('returnTitle')} className="print-area print-only">
      <PaperHeader seller={receipt.seller} language={language} />
      <p className="my-2 text-center text-[1.3em] font-bold">{t('returnTitle')}</p>
      {receipt.isCopy && <p className="my-2 border-y-2 border-current py-1 text-center font-bold">{copyNumber > 0 ? t('copyNumber', { number: formatNumber(copyNumber, format) }) : t('copy')}</p>}
      <dl className="my-2 border-t border-current pt-2">
        <PaperRow label={t('returnNumber')}>
          <bdi dir="ltr">{done.returnNumber}</bdi>
        </PaperRow>
        <PaperRow label={t('number')}>
          <bdi dir="ltr">{done.invoiceNumber}</bdi>
        </PaperRow>
        <PaperRow label={t('date')}>
          <bdi>{formatDateTime(done.completedAt ?? done.createdAt, format)}</bdi>
        </PaperRow>
      </dl>
      <ul className="border-y border-current">
        {done.lines.map((l) => (
          <li key={l.id} className="flex break-inside-avoid justify-between gap-2 py-1">
            <span>
              <bdi>{medicineNames({ nameEn: l.medicineNameEn, nameAr: l.medicineNameAr }, display, language).primary}</bdi> × <bdi>{formatNumber(l.quantityBaseUnits, format)}</bdi>{' '}
              <bdi>{localName({ nameEn: l.baseUnitNameEn, nameAr: l.baseUnitNameAr }, language)}</bdi>
            </span>
            <bdi>{formatAmount(l.refundAmount, format)}</bdi>
          </li>
        ))}
      </ul>
      <dl className="mt-2">
        <PaperRow label={t('refundTotal')} strong>
          <bdi>{formatMoney(done.refundTotal, format)}</bdi>
        </PaperRow>
        {done.refunds.map((r) => (
          <PaperRow
            key={r.id}
            label={
              <>
                {t(`methods.${r.method}`)} {r.terminalReference && <bdi dir="ltr">…{r.terminalReference}</bdi>}
              </>
            }
          >
            <bdi>{formatMoney(r.amount, format)}</bdi>
          </PaperRow>
        ))}
      </dl>
      {receipt.footer && <p className="mt-2 border-t border-current pt-2 text-center whitespace-pre-line">{receipt.footer}</p>}
    </article>
  );
}
