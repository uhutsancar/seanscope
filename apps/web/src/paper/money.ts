import type { TickRule } from './api';

/** Prices have at most four decimals (US sub-dollar ticks), so tick arithmetic runs on integers of 1/10 000. */
const UNITS = 10_000;
const toUnits = (value: number) => Math.round(value * UNITS);

const moneyFormats = new Map<string, Intl.NumberFormat>();

/** tr-TR currency format: ₺1.000,00 and $1.000,00. */
export function formatMoney(value: number, currency: string): string {
  let format = moneyFormats.get(currency);
  if (!format) {
    format = new Intl.NumberFormat('tr-TR', { style: 'currency', currency, minimumFractionDigits: 2 });
    moneyFormats.set(currency, format);
  }
  return format.format(value);
}

const quantityFormat = new Intl.NumberFormat('tr-TR', { maximumFractionDigits: 0 });
export const formatQuantity = (value: number | string) => quantityFormat.format(Number(value));

// Thousands written the Turkish way: 1.000, 12.500, 1.234.567. Only a correctly grouped number counts as one.
const GROUPED = /^[1-9]\d{0,2}(\.\d{3})+$/;
const PLAIN = /^\d+$/;

/**
 * Accepts what a Turkish keyboard types ("249,90", "1.000,50", "1.000") as well as "249.90". With a comma, dots may
 * only group thousands; without one, a correctly grouped "1.000" or "12.500" is a thousand and twelve and a half
 * thousand, as a Turkish reader means it, and any other single dot is the decimal point ("249.90", "1.5").
 * Anything else ("1.2.3", "1.00,5", "1,000.50") is refused rather than guessed: a misread limit price fills at once.
 */
export function parseDecimal(text: string): number | null {
  const trimmed = text.trim();
  let normalised: string;
  if (trimmed.includes(',')) {
    const [whole = '', fraction = '', ...rest] = trimmed.split(',');
    if (rest.length > 0 || !/^\d+$/.test(fraction) || !(PLAIN.test(whole) || GROUPED.test(whole)))
      return null;
    normalised = `${whole.replaceAll('.', '')}.${fraction}`;
  } else if (GROUPED.test(trimmed)) {
    normalised = trimmed.replaceAll('.', '');
  } else if (/^\d+(\.\d+)?$/.test(trimmed)) {
    normalised = trimmed;
  } else {
    return null;
  }
  const value = Number(normalised);
  return value > 0 ? value : null;
}

/** Whole shares: "1500" or a correctly grouped "1.500". "1.5" and "1,5" are refused, never read as 15. */
export function parseQuantity(text: string): number | null {
  const trimmed = text.trim();
  if (!PLAIN.test(trimmed) && !GROUPED.test(trimmed)) return null;
  const value = Number(trimmed.replaceAll('.', ''));
  return value > 0 ? value : null;
}

/** Same lookup as the server: the band containing the price, else the highest band starting below it. */
export function tickFor(rules: readonly TickRule[], market: string, price: number): number | null {
  let best: TickRule | null = null;
  for (const rule of rules) {
    if (rule.market !== market) continue;
    const from = Number(rule.from);
    if (price >= from && (rule.to === null || price <= Number(rule.to))) return Number(rule.tick);
    if (best === null || from <= price) best = rule;
  }
  return best ? Number(best.tick) : null;
}

export function isOnTick(rules: readonly TickRule[], market: string, price: number): boolean {
  const tick = tickFor(rules, market, price);
  return tick !== null && toUnits(price) % toUnits(tick) === 0;
}

export function nearestTick(rules: readonly TickRule[], market: string, price: number): number {
  const tick = tickFor(rules, market, price);
  if (tick === null) return price;
  const step = toUnits(tick);
  return Math.max(step, Math.round(toUnits(price) / step) * step) / UNITS;
}

/** One tick up or down; stepping down across a band edge uses the lower band's tick. */
export function stepPrice(
  rules: readonly TickRule[],
  market: string,
  price: number,
  direction: 1 | -1,
): number {
  const base = nearestTick(rules, market, price);
  const probe = direction === 1 ? base : base - 1 / UNITS;
  const tick = tickFor(rules, market, probe) ?? 0;
  const next = (toUnits(base) + direction * toUnits(tick)) / UNITS;
  return next > 0 ? next : base;
}

/** Enough decimals to show the tick exactly (0.25 → 2, 0.0001 → 4). */
export function priceText(value: number, tick: number | null): string {
  const digits = tick !== null && tick < 0.01 ? 4 : 2;
  return value.toLocaleString('tr-TR', {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
    useGrouping: false,
  });
}
