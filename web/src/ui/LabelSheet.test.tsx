import { render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { printLabels } from '../lib/print';
import { Barcode } from './Barcode';
import { LabelSheet } from './LabelSheet';

afterEach(() => vi.restoreAllMocks());

// US-03-18-AC1: every copy is on the paper, and the screen reader hears each label once
it('has every copy in the exact size', () => {
  const { container } = render(
    <LabelSheet
      title="Labels"
      size={{ widthMm: 50, heightMm: 30 }}
      labels={[
        { id: 'a', copies: 3, content: 'Panadol' },
        { id: 'b', copies: 1, content: 'Augmentin' },
      ]}
    />,
  );
  const labels = [...container.querySelectorAll<HTMLElement>('.label')];
  expect(labels.map((l) => l.textContent)).toEqual(['Panadol', 'Panadol', 'Panadol', 'Augmentin']);
  expect(labels.map((l) => l.classList.contains('print-only'))).toEqual([false, true, true, false]);
  expect(labels[0].style).toMatchObject({ width: '50mm', height: '30mm' });
});

it('sets the size of the paper while it prints', () => {
  const rules = () => document.adoptedStyleSheets.flatMap((s) => [...s.cssRules]).map((r) => r.cssText).join(' ');
  const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  printLabels({ widthMm: 38, heightMm: 25 });
  expect(print).toHaveBeenCalledOnce();
  expect(rules()).toContain('size: 38mm 25mm');
  expect(document.documentElement.dataset.paper).toBe('Label');
  window.dispatchEvent(new Event('afterprint'));
  expect(rules()).toBe('');
  expect(document.documentElement.dataset.paper).toBeUndefined();
});

// US-03-18-AC2
it('draws a barcode, and writes a code that is too long for the label as text only', () => {
  render(<Barcode code="5901234123457" widthMm={36} heightMm={8} />);
  const svg = screen.getByRole('img', { name: 'EAN-13 5901234123457' });
  expect(svg).toHaveAttribute('width', '28.25mm');
  expect(svg.querySelectorAll('style')).toHaveLength(0);
  render(<Barcode code="ABCDEFGHIJKLMNOPQRSTUVWXYZ" widthMm={36} heightMm={8} />);
  expect(screen.getAllByRole('img')).toHaveLength(1);
  expect(screen.getByText('ABCDEFGHIJKLMNOPQRSTUVWXYZ')).toBeInTheDocument();
});
