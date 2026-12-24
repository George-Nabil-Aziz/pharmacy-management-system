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
  const style = document.createElement('style');
  style.textContent = paper === 'A4' ? '@page { size: A4; margin: 15mm }' : `@page { size: 80mm ${Math.max(height, 80) + 4 * RECEIPT_MARGIN}mm; margin: ${RECEIPT_MARGIN}mm }`;
  document.head.append(style);
  window.addEventListener(
    'afterprint',
    () => {
      style.remove();
      delete root.dataset.paper;
    },
    { once: true },
  );
  window.print();
}
