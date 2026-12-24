import { useState, type ReactNode } from 'react';
import { Button } from './Button';
import { Section } from './Section';

/** A part of a page that is only requested when the user asks for it, for data whose every reading is recorded. */
export function OnDemand({ title, help, openLabel, children }: { title: string; help: string; openLabel: string; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  if (open) return children;
  return (
    <Section title={title}>
      <div className="space-y-3 rounded-md border border-line bg-surface p-4">
        <p className="text-muted">{help}</p>
        <Button variant="secondary" onClick={() => setOpen(true)}>
          {openLabel}
        </Button>
      </div>
    </Section>
  );
}
