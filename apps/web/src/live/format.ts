/** Shown where a value is missing; a word rather than a dash, so the cell still reads as a sentence. */
export const EMPTY_VALUE = 'Yok';

const SUB_UNIT_DIGITS = 4;
const PRICE_DIGITS = 2;

const priceFormats = new Map<number, Intl.NumberFormat>();
const priceFormat = (digits: number) => {
  let format = priceFormats.get(digits);
  if (!format) {
    format = new Intl.NumberFormat('tr-TR', { minimumFractionDigits: digits, maximumFractionDigits: digits });
    priceFormats.set(digits, format);
  }
  return format;
};

const changeFormat = new Intl.NumberFormat('tr-TR', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
  signDisplay: 'exceptZero',
});

const volumeFormat = new Intl.NumberFormat('tr-TR', { notation: 'compact', maximumFractionDigits: 1 });

/** Prices under one unit trade in 0.0001 steps (US), so they keep four decimals; everything else shows two. */
export const priceDigits = (price: number) => (Math.abs(price) < 1 ? SUB_UNIT_DIGITS : PRICE_DIGITS);

export function formatPrice(text: string | null | undefined): string {
  if (text === null || text === undefined) return EMPTY_VALUE;
  const value = Number(text);
  return priceFormat(priceDigits(value)).format(value);
}

export function formatChange(text: string | null | undefined): string {
  if (text === null || text === undefined) return EMPTY_VALUE;
  return changeFormat.format(Number(text));
}

export function formatVolume(text: string | null | undefined): string {
  if (text === null || text === undefined) return EMPTY_VALUE;
  return volumeFormat.format(Number(text));
}

export type Direction = 'rise' | 'fall' | 'flat';

export const directionOf = (text: string | null | undefined): Direction => {
  const value = text === null || text === undefined ? 0 : Number(text);
  return value > 0 ? 'rise' : value < 0 ? 'fall' : 'flat';
};
