import { barcodeBars, moduleWidth } from '../lib/barcode';

interface BarcodeProps {
  code: string;
  /** Space on the paper, the white margins of the code included. */
  widthMm: number;
  heightMm: number;
}

/** A barcode in the size of the paper, with the code as text under it. A code too long to be scanned in this space is only text. */
export function Barcode({ code, widthMm, heightMm }: BarcodeProps) {
  const bars = barcodeBars(code);
  const module = bars && moduleWidth(bars, widthMm);
  const count = bars ? bars.quiet[0] + bars.modules.length + bars.quiet[1] : 0;
  return (
    <span dir="ltr" className="flex flex-col items-center">
      {bars && module && (
        <svg
          role="img"
          aria-label={`${bars.symbology} ${code}`}
          width={`${count * module}mm`}
          height={`${heightMm}mm`}
          viewBox={`0 0 ${count} 1`}
          preserveAspectRatio="none"
          shapeRendering="crispEdges"
        >
          <rect width={count} height={1} fill="#fff" />
          <path d={[...bars.modules.matchAll(/1+/g)].map((m) => `M${bars.quiet[0] + m.index} 0h${m[0].length}v1h-${m[0].length}z`).join('')} fill="#000" />
        </svg>
      )}
      <span className="font-mono text-[6pt] leading-tight break-all">{code}</span>
    </span>
  );
}
