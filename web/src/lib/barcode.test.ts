import { describe, expect, it } from 'vitest';
import { barcodeBars, moduleWidth } from './barcode';

const modules = (code: string) => barcodeBars(code)!.modules;

/** Reads Code 128 back without the code under test: the start, the values and the check sign of ISO/IEC 15417. */
function read(bars: string): string {
  const signs = bars.slice(0, -13).match(/.{11}/g)!;
  const value = (sign: string) => ALL.indexOf(sign);
  const [start, ...rest] = signs.map(value);
  const check = rest.pop()!;
  expect(rest.reduce((sum, v, i) => sum + v * (i + 1), start) % 103).toBe(check);
  expect(bars.slice(-13)).toBe('1100011101011');
  let inC = start === 105;
  let text = '';
  for (const v of rest) {
    if (v === 99 && !inC) inC = true;
    else if (v === 100 && inC) inC = false;
    else text += inC ? String(v).padStart(2, '0') : String.fromCharCode(v + 32);
  }
  return text;
}

// The bars of the values 0-105 as published with the free JsBarcode library (src/barcodes/CODE128/constants.js).
const ALL = `
  11011001100 11001101100 11001100110 10010011000 10010001100 10001001100 10011001000 10011000100 10001100100 11001001000
  11001000100 11000100100 10110011100 10011011100 10011001110 10111001100 10011101100 10011100110 11001110010 11001011100
  11001001110 11011100100 11001110100 11101101110 11101001100 11100101100 11100100110 11101100100 11100110100 11100110010
  11011011000 11011000110 11000110110 10100011000 10001011000 10001000110 10110001000 10001101000 10001100010 11010001000
  11000101000 11000100010 10110111000 10110001110 10001101110 10111011000 10111000110 10001110110 11101110110 11010001110
  11000101110 11011101000 11011100010 11011101110 11101011000 11101000110 11100010110 11101101000 11101100010 11100011010
  11101111010 11001000010 11110001010 10100110000 10100001100 10010110000 10010000110 10000101100 10000100110 10110010000
  10110000100 10011010000 10011000010 10000110100 10000110010 11000010010 11001010000 11110111010 11000010100 10001111010
  10100111100 10010111100 10010011110 10111100100 10011110100 10011110010 11110100100 11110010100 11110010010 11011011110
  11011110110 11110110110 10101111000 10100011110 10001011110 10111101000 10111100010 11110101000 11110100010 10111011110
  10111101110 11101011110 11110101110 11010000100 11010010000 11010011100
`.trim().split(/\s+/);

// US-03-18-AC2, TS-03-095
describe('barcode', () => {
  it.each([
    // Published encodings: the tests of JsBarcode (test/node/EAN-UPC.test.js)
    ['5901234123457', '10100010110100111011001100100110111101001110101010110011011011001000010101110010011101000100101'],
    // UPC-A 123456789999, which is this number without its leading zero
    ['0123456789999', '10100110010010011011110101000110110001010111101010100010010010001110100111010011101001110100101'],
  ])('writes %s as EAN-13', (code, bars) => {
    expect(barcodeBars(code)).toMatchObject({ symbology: 'EAN-13', modules: bars });
  });

  // The same source, src/barcodes/EAN_UPC/constants.js: L is a sign with an odd number of black modules, G one with an even number
  it.each(['LLLLLL', 'LLGLGG', 'LLGGLG', 'LLGGGL', 'LGLLGG', 'LGGLLG', 'LGGGLL', 'LGLGLG', 'LGLGGL', 'LGGLGL'].map((sets, first) => [first, sets] as const))('writes the first digit %i as the sets %s', (first, sets) => {
    const code = [...Array(10).keys()].map((check) => `${first}00000000000${check}`).find((c) => barcodeBars(c)!.symbology === 'EAN-13')!;
    const signs = modules(code).slice(3, 45).match(/.{7}/g)!;
    expect(signs.map((sign) => (sign.replaceAll('0', '').length % 2 ? 'L' : 'G')).join('')).toBe(sets);
  });

  it.each([
    // The same source, test/node/CODE128.test.js
    ['a@B=1', '110100100001001011000011000110110100010110001110011001010011100110110111001001100011101011'],
    ['123456', '11010011100101100111001000101100011100010110100011011101100011101011'],
  ])('writes %s as Code 128', (code, bars) => {
    expect(barcodeBars(code)).toMatchObject({ symbology: 'Code 128', modules: bars });
  });

  it('uses EAN-13 only for 13 digits with a right check digit', () => {
    for (const code of ['5901234123458', '590123412345', '12345670', '06221234567895', 'AB-590123412345', 'A']) expect(barcodeBars(code)?.symbology).toBe('Code 128');
  });

  it.each(['A', '7', '42', '1234', '12345', '123456789', 'AB1234', 'AB12345', 'AB12345C', 'AB123456C', 'AB1234567-x', 'med_1.2-Z', '1234AB5678', ' ~'])('can be read back: %s', (code) => {
    expect(read(modules(code))).toBe(code);
  });

  it('uses every sign as published', () => {
    const digits = Array.from({ length: 100 }, (_, i) => String(i).padStart(2, '0')).join('');
    expect(read(modules(digits))).toBe(digits);
    const printable = Array.from({ length: 95 }, (_, i) => String.fromCharCode(i + 32)).join('');
    expect(read(modules(printable))).toBe(printable);
  });

  it('is not made of text that has no bars', () => {
    expect(barcodeBars('')).toBeNull();
    expect(barcodeBars('دواء')).toBeNull();
  });

  // NFR-03-007: a width that the label allows and that a scanner can read
  it('takes whole printer dots when they fit, and nothing that a scanner cannot read', () => {
    const ean = barcodeBars('5901234123457')!;
    expect(moduleWidth(ean, 36)).toBe(0.25);
    expect(moduleWidth(ean, 48)).toBe(0.375);
    expect(moduleWidth(ean, 200)).toBe(0.375);
    expect(moduleWidth(barcodeBars('ABCDEFGHIJ')!, 36)).toBeCloseTo(36 / 165, 6);
    expect(moduleWidth(barcodeBars('ABCDEFGHIJKLMNOPQRSTUVWXYZ')!, 48)).toBeNull();
  });
});
