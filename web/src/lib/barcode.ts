/** Bars and spaces of a barcode from left to right: `1` is a black module, `0` a white one. */
export interface BarcodeBars {
  symbology: 'EAN-13' | 'Code 128';
  modules: string;
  /** White modules that a scanner needs before and after the bars. */
  quiet: readonly [start: number, end: number];
}

/** EAN-13 for 13 digits with a right check digit, Code 128 for everything else (FR-03-040). Null when the text cannot be a barcode. */
export function barcodeBars(code: string): BarcodeBars | null {
  if (isEan13(code)) return { symbology: 'EAN-13', modules: ean13(code), quiet: [11, 7] };
  return /^[ -~]+$/.test(code) ? { symbology: 'Code 128', modules: code128(code), quiet: [10, 10] } : null;
}

const isEan13 = (code: string) => /^[0-9]{13}$/.test(code) && [...code].reduce((sum, digit, i) => sum + Number(digit) * (i % 2 ? 3 : 1), 0) % 10 === 0;

// ISO/IEC 15420. The right half is the inverse of set A, and set B is the right half read backwards.
const SET_A = ['0001101', '0011001', '0010011', '0111101', '0100011', '0110001', '0101111', '0111011', '0110111', '0001011'];
const RIGHT = SET_A.map((bits) => [...bits].map((bit) => (bit === '1' ? '0' : '1')).join(''));
const SET_B = RIGHT.map((bits) => [...bits].reverse().join(''));
/** The first digit has no bars: it chooses the sets of the next six. */
const PARITY = ['AAAAAA', 'AABABB', 'AABBAB', 'AABBBA', 'ABAABB', 'ABBAAB', 'ABBBAA', 'ABABAB', 'ABABBA', 'ABBABA'];

function ean13(code: string): string {
  const [first, ...digits] = [...code].map(Number);
  const left = digits.slice(0, 6).map((digit, i) => (PARITY[first][i] === 'A' ? SET_A : SET_B)[digit]);
  const right = digits.slice(6).map((digit) => RIGHT[digit]);
  return `101${left.join('')}01010${right.join('')}101`;
}

/** Widths of bar, space, bar ... of the values 0-105 and the stop sign (ISO/IEC 15417). */
const WIDTHS = (
  '212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 221312 231212 112232 122132 122231 113222 ' +
  '123122 123221 223211 221132 221231 213212 223112 312131 311222 321122 321221 312212 322112 322211 212123 212321 ' +
  '232121 111323 131123 131321 112313 132113 132311 211313 231113 231311 112133 112331 132131 113123 113321 133121 ' +
  '313121 211331 231131 213113 213311 213131 311123 311321 331121 312113 312311 332111 314111 221411 431111 111224 ' +
  '111422 121124 121421 141122 141221 112214 112412 122114 122411 142112 142211 241211 221114 413111 241112 134111 ' +
  '111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 214121 412121 111143 111341 131141 114113 ' +
  '114311 411113 411311 113141 114131 311141 411131 211412 211214 211232 2331112'
).split(' ');
const CODE_C = 99;
const CODE_B = 100;
const START_B = 104;
const START_C = 105;
const STOP = 106;

function code128(code: string): string {
  const values = code128Values(code);
  const check = values.reduce((sum, value, i) => sum + value * Math.max(i, 1), 0) % 103;
  return [...values, check, STOP].map((value) => [...WIDTHS[value]].map((width, i) => (i % 2 ? '0' : '1').repeat(Number(width))).join('')).join('');
}

/** Set C writes two digits in one sign, so it is used where a row of digits is long enough to pay for the change of the set. */
function code128Values(code: string): number[] {
  const values: number[] = [];
  let inC = false;
  const chooseSet = (wanted: boolean) => {
    if (values.length === 0) values.push(wanted ? START_C : START_B);
    else if (wanted !== inC) values.push(wanted ? CODE_C : CODE_B);
    inC = wanted;
  };
  let at = 0;
  while (at < code.length) {
    const digits = /^[0-9]*/.exec(code.slice(at))![0].length;
    const atEdge = at === 0 || at + digits === code.length;
    if (digits >= (atEdge ? 4 : 6) && (digits % 2 === 0 || at === 0)) {
      chooseSet(true);
      for (const end = at + digits - (digits % 2); at < end; at += 2) values.push(Number(code.slice(at, at + 2)));
    } else {
      chooseSet(false);
      values.push(code.charCodeAt(at) - 32);
      at++;
    }
  }
  return values;
}

/** Usual label printers have 8 dots per mm. Bars of whole dots are all equally sharp. */
const DOT_MM = 0.125;
const MAX_DOTS = 3;
/** Narrower bars are not read reliably by a usual scanner. */
const MIN_MODULE_MM = 0.17;

/** Width of one module in mm for a barcode in this space (with its white margins), or null when the code is too long for it. */
export function moduleWidth(bars: BarcodeBars, availableMm: number): number | null {
  const exact = availableMm / (bars.quiet[0] + bars.modules.length + bars.quiet[1]);
  const dots = Math.min(Math.floor(exact / DOT_MM), MAX_DOTS);
  if (dots >= 2) return dots * DOT_MM;
  return exact >= MIN_MODULE_MM ? exact : null;
}
