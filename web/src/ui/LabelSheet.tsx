import { Fragment, type ReactNode } from 'react';
import type { LabelSize } from '../lib/print';

export interface Label {
  id: string;
  copies: number;
  content: ReactNode;
}

/**
 * Labels in their exact size. The screen shows each label once; the paper gets every copy, one label on a page.
 * Print it with `printLabels(size)`; the rest of the page needs `print:hidden`.
 */
export function LabelSheet({ title, size, labels }: { title: string; size: LabelSize; labels: Label[] }) {
  const box = { width: `${size.widthMm}mm`, height: `${size.heightMm}mm` };
  return (
    <section aria-label={title} className="label-sheet flex flex-wrap gap-3">
      {labels.map((label) => (
        <Fragment key={label.id}>
          {Array.from({ length: label.copies }, (_, copy) => (
            <div key={copy} style={box} aria-hidden={copy > 0} className={`label overflow-hidden rounded-sm border border-line bg-white p-[1mm] text-black ${copy > 0 ? 'print-only' : ''}`}>
              {label.content}
            </div>
          ))}
        </Fragment>
      ))}
    </section>
  );
}
