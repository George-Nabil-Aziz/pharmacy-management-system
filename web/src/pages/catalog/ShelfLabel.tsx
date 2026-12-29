import { formatDate, formatMoney } from '../../lib/format';
import { localized } from '../../lib/localName';
import type { LabelSize } from '../../lib/print';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Barcode } from '../../ui/Barcode';
import type { ShelfLabelData } from './ShelfLabelsPage';

/** One shelf label: both names, strength and form, price and date, barcode. What is too long is cut at the end of its line. */
export function ShelfLabel({ label, size, printDate }: { label: ShelfLabelData; size: LabelSize; printDate: string }) {
  const format = useFormatSettings();
  const large = size.heightMm > 25;
  return (
    <div className={`flex h-full flex-col justify-between leading-tight ${large ? 'text-[7pt]' : 'text-[6pt]'}`}>
      <div>
        <p dir="ltr" className={`truncate font-bold ${large ? 'text-[8.5pt]' : 'text-[7pt]'}`}>
          {label.tradeNameEn}
        </p>
        {label.tradeNameAr && (
          <p dir="rtl" className={`truncate font-bold ${large ? 'text-[8.5pt]' : 'text-[7pt]'}`}>
            {label.tradeNameAr}
          </p>
        )}
        <p className="truncate">
          <bdi>{label.strengthText}</bdi> {localized(label.dosageForm, format.language)}
        </p>
      </div>
      <div className="flex items-baseline justify-between gap-1">
        <strong className={large ? 'text-[11pt]' : 'text-[9pt]'}>{formatMoney(label.packPrice, format)}</strong>
        <span className="text-[5pt]">{formatDate(printDate, format)}</span>
      </div>
      {label.barcode && <Barcode code={label.barcode} widthMm={size.widthMm - 2} heightMm={large ? 8 : 6} />}
    </div>
  );
}
