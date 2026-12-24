import { useEffect, useRef } from 'react';
import { toWesternDigits } from '../../lib/format';

const MAX_INTERVAL = 50;
const MIN_LENGTH = 6;

/**
 * Tells a barcode scanner from a person (FR-06-004): at least 6 characters, at most 50 ms apart, then Enter. Give it every
 * key with its time; `first` marks the start of what may become a code, `code` is the finished one.
 */
export function createScanReader() {
  let [buffer, last] = ['', -Infinity];
  return (key: string, time: number): { first?: boolean; code?: string } => {
    const fast = time - last <= MAX_INTERVAL;
    if (key === 'Enter') {
      const code = fast && buffer.length >= MIN_LENGTH ? buffer : undefined;
      buffer = '';
      return { code };
    }
    const first = !fast || buffer === '';
    buffer = first ? key : buffer + key;
    last = time;
    return { first };
  };
}

/** The character a scanner meant: with an Arabic keyboard layout its letters arrive as Arabic ones. */
function characterOf(e: KeyboardEvent): string | null {
  if (e.ctrlKey || e.altKey || e.metaKey || e.repeat) return null;
  if (e.key === 'Enter') return 'Enter';
  if (e.key.length !== 1) return null;
  const key = toWesternDigits(e.key);
  if (/^[ -~]$/.test(key)) return key;
  const letter = /^Key([A-Z])$/.exec(e.code)?.[1];
  return letter ? (e.shiftKey ? letter : letter.toLowerCase()) : null;
}

/** Listens for scanned codes wherever the focus is. What the scanner typed into a field is taken out of it again. */
export function useScanner(onScan: (code: string) => void) {
  const handler = useRef(onScan);
  useEffect(() => {
    handler.current = onScan;
  });
  useEffect(() => {
    const read = createScanReader();
    let field: { input: HTMLInputElement | HTMLTextAreaElement; value: string } | null = null;
    const onKeyDown = (e: KeyboardEvent) => {
      const character = characterOf(e);
      if (!character) return;
      const { first, code } = read(character, e.timeStamp);
      if (first) {
        const target = e.target;
        field = target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement ? { input: target, value: target.value } : null;
      }
      if (code === undefined) return;
      e.preventDefault();
      e.stopImmediatePropagation(); // Enter would press a button or pick a search result
      if (field) setValue(field.input, field.value);
      handler.current(code);
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, []);
}

/** Like typing: React hears about it. */
function setValue(input: HTMLInputElement | HTMLTextAreaElement, value: string) {
  const prototype = input instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  Object.getOwnPropertyDescriptor(prototype, 'value')!.set!.call(input, value);
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

/** A short low tone: something was not accepted. Silent where the browser has no sound. */
export function beep() {
  try {
    const audio = new AudioContext();
    const tone = audio.createOscillator();
    tone.frequency.value = 220;
    tone.connect(audio.destination);
    tone.start();
    tone.stop(audio.currentTime + 0.25);
    tone.onended = () => void audio.close();
  } catch {
    // the message on the screen says the same
  }
}
