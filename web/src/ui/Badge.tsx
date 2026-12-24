import type { ReactNode } from 'react';

const tones = { neutral: 'border border-line text-muted', good: 'bg-accent-soft text-ink', warning: 'bg-warning-soft text-warning', danger: 'bg-danger-soft text-danger' };

/** A short status in words; the colour only repeats it. */
export function Badge({ tone = 'neutral', children }: { tone?: keyof typeof tones; children: ReactNode }) {
  return <span className={`inline-block rounded-full px-2.5 py-0.5 text-sm whitespace-nowrap ${tones[tone]}`}>{children}</span>;
}
