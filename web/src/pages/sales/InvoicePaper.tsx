import { useTranslation } from 'react-i18next';
import { formatAmount, formatDateTime, formatMoney, formatNumber, medicineNames } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { PaperHeader, PaperRow as Row } from './PaperParts';
import type { Invoice, SaleLine } from './sales';

/** An invoice on receipt or A4 paper, in the language that was asked for and not that of the interface (US-06-16, SPEC-06 §8.6). */
export function InvoicePaper({ invoice }: { invoice: Invoice }) {
  const { i18n } = useTranslation();
  const { sale, seller, language, copyNumber } = invoice;
  const t = i18n.getFixedT(language, 'invoice');
  const format = { ...useFormatSettings(), language, timeZone: invoice.timeZone };
  const display = useOrganizationSetting<'EnglishPrimary' | 'UiLanguagePrimary'>('MedicineNameDisplay', 'EnglishPrimary');
  const money = (value: number) => <bdi>{formatMoney(value, format)}</bdi>;
  const nameOf = (l: SaleLine) => medicineNames({ nameEn: l.medicineNameEn, nameAr: l.medicineNameAr }, display, language).primary;
  const quantityOf = (l: SaleLine) => (
    <>
      <bdi>{formatNumber(l.quantity, format)}</bdi> <bdi>{l.unit === 'Pack' ? t('pack') : localName({ nameEn: l.baseUnitNameEn, nameAr: l.baseUnitNameAr }, language)}</bdi>
    </>
  );
  const discounts = sale.lineDiscountTotal + sale.invoiceDiscountAmount;
  const prescriptions = [...new Set(sale.lines.flatMap((l) => l.prescription?.prescriptionNumber ?? []))];
  /** What the patient can still collect, once for each item (US-06-27). */
  const remaining = sale.lines.filter((l, i) => l.prescription && l.prescription.remainingBaseUnits > 0 && sale.lines.findIndex((o) => o.prescription?.itemId === l.prescription!.itemId) === i);
  const thermal = invoice.format === 'Thermal80mm';
  return (
    <article dir={language === 'ar' ? 'rtl' : 'ltr'} lang={language} aria-label={t('title')} className="print-area print-only">
      <PaperHeader seller={seller} language={language} />
      {invoice.isCopy && <p className="my-2 border-y-2 border-current py-1 text-center text-[1.3em] font-bold">{copyNumber > 0 ? t('copyNumber', { number: formatNumber(copyNumber, format) }) : t('copy')}</p>}
      {sale.void && (
        <p className="my-2 border-2 border-current p-1 text-center font-bold">
          <span className="block text-[1.5em]">{t('voided')}</span> <bdi>{formatDateTime(sale.void.voidedAt, format)}</bdi>
        </p>
      )}
      <dl className="my-2 border-t border-current pt-2">
        <Row label={t('number')}>
          <bdi dir="ltr">{sale.invoiceNumber}</bdi>
        </Row>
        <Row label={t('date')}>
          <bdi>{formatDateTime(sale.completedAt, format)}</bdi>
        </Row>
        <Row label={t('cashier')}>
          <bdi>{sale.cashierName}</bdi>
        </Row>
        {sale.patient && (
          <Row label={t('patient')}>
            <bdi>{sale.patient.fullName}</bdi>
          </Row>
        )}
        {prescriptions.length > 0 && (
          <Row label={t('prescription')}>
            <bdi dir="ltr">{prescriptions.join(', ')}</bdi>
          </Row>
        )}
      </dl>
      {thermal ? (
        <ul className="border-y border-current">
          {sale.lines.map((l) => (
            <li key={l.id} className="break-inside-avoid border-b border-dotted border-current py-1 last:border-b-0">
              <p>
                <bdi>{nameOf(l)}</bdi>
              </p>
              <p className="flex justify-between gap-2">
                <span>
                  {quantityOf(l)} × <bdi>{formatAmount(l.unitPrice, format, 4)}</bdi>
                </span>
                <bdi>{formatAmount(l.grossAmount, format)}</bdi>
              </p>
              {l.lineDiscountAmount > 0 && (
                <p className="flex justify-between gap-2">
                  <span>{t('discount')}</span>
                  <bdi dir="ltr">{formatAmount(-l.lineDiscountAmount, format)}</bdi>
                </p>
              )}
            </li>
          ))}
        </ul>
      ) : (
        <table className="w-full border-collapse border-y border-current">
          <thead>
            <tr className="border-b border-current">
              <th className="text-start">{t('item')}</th>
              <th className="text-start">{t('quantity')}</th>
              <th className="text-end">{t('unitPrice')}</th>
              <th className="text-end">{t('discount')}</th>
              <th className="text-end">{t('taxRate')}</th>
              <th className="text-end">{t('lineTotal')}</th>
            </tr>
          </thead>
          <tbody>
            {sale.lines.map((l) => (
              <tr key={l.id} className="border-b border-dotted border-current align-top last:border-b-0">
                <td>
                  <bdi>{nameOf(l)}</bdi>
                </td>
                <td>{quantityOf(l)}</td>
                <td className="text-end">
                  <bdi>{formatAmount(l.unitPrice, format, 4)}</bdi>
                </td>
                <td className="text-end">
                  <bdi>{formatAmount(l.lineDiscountAmount, format)}</bdi>
                </td>
                <td className="text-end">
                  <bdi dir="ltr">{formatNumber(l.taxRatePercent, format)}%</bdi>
                </td>
                <td className="text-end">
                  <bdi>{formatAmount(l.grossAmount - l.lineDiscountAmount, format)}</bdi>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <div className={thermal ? '' : 'ms-auto w-1/2 break-inside-avoid'}>
        <dl className="mt-2">
          <Row label={t('gross')}>{money(sale.grossAmount)}</Row>
          {discounts > 0 && <Row label={t('discounts')}>{money(discounts)}</Row>}
          <Row label={t('net')}>{money(sale.netAmount)}</Row>
          {invoice.taxes.map((tax) => (
            <Row key={tax.ratePercent} label={t('taxAt', { rate: formatNumber(tax.ratePercent, format) })}>
              {money(tax.taxAmount)}
            </Row>
          ))}
          <Row label={t('total')} strong>
            {money(sale.totalAmount)}
          </Row>
        </dl>
        <dl className="mt-2 border-t border-current pt-2">
          {sale.payments.map((p) => (
            <Row
              key={p.id}
              label={
                <>
                  {t(`methods.${p.method}`)} {p.terminalReference && <bdi dir="ltr">…{p.terminalReference}</bdi>}
                </>
              }
            >
              {money(p.amount)}
            </Row>
          ))}
          {sale.payments.some((p) => p.tenderedAmount !== null) && (
            <>
              <Row label={t('tendered')}>{money(sale.payments.reduce((sum, p) => sum + (p.tenderedAmount ?? 0), 0))}</Row>
              <Row label={t('change')}>{money(sale.changeAmount)}</Row>
            </>
          )}
        </dl>
      </div>
      {remaining.length > 0 && !sale.void && (
        <section className="mt-2 border-t border-current pt-2">
          <p className="font-bold">{t('remainingTitle')}</p>
          {remaining.map((l) => (
            <p key={l.prescription!.itemId} className="flex justify-between gap-2">
              <bdi>{nameOf(l)}</bdi>
              <span>
                <bdi>{formatNumber(l.prescription!.remainingBaseUnits, format)}</bdi> <bdi>{localName({ nameEn: l.baseUnitNameEn, nameAr: l.baseUnitNameAr }, language)}</bdi>
              </span>
            </p>
          ))}
        </section>
      )}
      {sale.pricesIncludeTax && <p className="mt-2 text-center">{t('taxIncluded')}</p>}
      {invoice.footer && <p className="mt-2 border-t border-current pt-2 text-center whitespace-pre-line">{invoice.footer}</p>}
    </article>
  );
}
