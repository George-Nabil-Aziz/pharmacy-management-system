export type Paper = 'Thermal80mm' | 'A4';

const MM_PER_PIXEL = 25.4 / 96;
const RECEIPT_MARGIN = 4;

/**
 * Prints the element with the class `print-area` on receipt or A4 paper (index.css has the look of both; everything else
 * on the page is hidden with `print:hidden`). A receipt is one page as long as its content, so the printer cuts it once.
 */
export function printPage(paper: Paper): void {
  const root = document.documentElement;
  root.dataset.paper = paper; // already has the printed width, so the height can be measured
  const height = Math.ceil((document.querySelector<HTMLElement>('.print-area')?.offsetHeight ?? 0) * MM_PER_PIXEL);
  printWith(paper === 'A4' ? '@page { size: A4; margin: 15mm }' : `@page { size: 80mm ${Math.max(height, 80) + 4 * RECEIPT_MARGIN}mm; margin: ${RECEIPT_MARGIN}mm }`);
}

export interface LabelSize {
  widthMm: number;
  heightMm: number;
}

/** Prints the `LabelSheet` of the page: every page is one label of this size, without margins. */
export function printLabels({ widthMm, heightMm }: LabelSize): void {
  document.documentElement.dataset.paper = 'Label';
  printWith(`@page { size: ${widthMm}mm ${heightMm}mm; margin: 0 }`);
}

function printWith(pageRule: string): void {
  // A style element would be refused by the content security policy.
  const style = new CSSStyleSheet();
  style.replaceSync(pageRule);
  document.adoptedStyleSheets = [...document.adoptedStyleSheets, style];
  window.addEventListener(
    'afterprint',
    () => {
      document.adoptedStyleSheets = document.adoptedStyleSheets.filter((s) => s !== style);
      delete document.documentElement.dataset.paper;
    },
    { once: true },
  );
  window.print();
}
