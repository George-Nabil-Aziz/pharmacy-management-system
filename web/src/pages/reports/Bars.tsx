import { useFormatSettings } from '../../lib/useFormatSettings';

const [WIDTH, HEIGHT, GAP] = [120, 8, 3];

/** One bar for each value, one below the other, as long as its part of the largest one. The numbers are in the columns beside it, so it is not read aloud. */
export function Bars({ values, max }: { values: number[]; max: number }) {
  const { language } = useFormatSettings();
  const width = (value: number) => (max > 0 ? Math.max(0, (value / max) * WIDTH) : 0);
  return (
    <svg width={WIDTH} height={values.length * (HEIGHT + GAP) - GAP} aria-hidden="true" className="block">
      {values.map((value, i) => (
        <rect key={i} x={language === 'ar' ? WIDTH - width(value) : 0} y={i * (HEIGHT + GAP)} width={width(value)} height={HEIGHT} rx={2} className={i === 0 ? 'fill-accent' : 'fill-field-line'} />
      ))}
    </svg>
  );
}
