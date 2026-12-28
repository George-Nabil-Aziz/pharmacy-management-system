import qrcode from 'qrcode-generator';

/** Margin that a camera needs around the code, in modules. */
const QUIET = 4;

/** A QR code drawn in this browser: what it contains goes to no other service. Black on white in both themes, because cameras expect that. */
export function QrCode({ text, label }: { text: string; label: string }) {
  const code = qrcode(0, 'M');
  code.addData(text);
  code.make();
  const count = code.getModuleCount();
  const indexes = Array.from({ length: count }, (_, i) => i);
  const path = indexes.flatMap((y) => indexes.filter((x) => code.isDark(y, x)).map((x) => `M${x + QUIET} ${y + QUIET}h1v1h-1z`)).join('');
  const size = count + 2 * QUIET;
  return (
    <svg role="img" aria-label={label} viewBox={`0 0 ${size} ${size}`} shapeRendering="crispEdges" className="mx-auto w-56 rounded-md">
      <rect width={size} height={size} fill="#fff" />
      <path d={path} fill="#000" />
    </svg>
  );
}
