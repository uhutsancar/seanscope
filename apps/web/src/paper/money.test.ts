import { describe, expect, it } from 'vitest';
import type { TickRule } from './api';
import { formatMoney, isOnTick, nearestTick, parseDecimal, parseQuantity, stepPrice, tickFor } from './money';

const rules: TickRule[] = [
  { market: 'BIST', from: '100', to: '249.9', tick: '0.1' },
  { market: 'BIST', from: '250', to: '499.75', tick: '0.25' },
  { market: 'US', from: '0', to: '0.9999', tick: '0.0001' },
  { market: 'US', from: '1', to: null, tick: '0.01' },
];

describe('tick arithmetic', () => {
  it('finds the band of a price like the server does', () => {
    expect(tickFor(rules, 'BIST', 249.9)).toBe(0.1);
    expect(tickFor(rules, 'BIST', 250)).toBe(0.25);
    expect(tickFor(rules, 'US', 0.5)).toBe(0.0001);
  });

  it('flags prices off their tick without float noise', () => {
    expect(isOnTick(rules, 'BIST', 249.9)).toBe(true);
    expect(isOnTick(rules, 'BIST', 250.25)).toBe(true);
    expect(isOnTick(rules, 'BIST', 250.1)).toBe(false);
    expect(isOnTick(rules, 'US', 187.25)).toBe(true);
    expect(isOnTick(rules, 'US', 187.255)).toBe(false);
  });

  it('snaps a chart price to the nearest valid one', () => {
    expect(nearestTick(rules, 'BIST', 249.93)).toBe(249.9);
    expect(nearestTick(rules, 'BIST', 250.37)).toBe(250.25);
    expect(nearestTick(rules, 'US', 0.12345)).toBe(0.1235);
  });

  it('steps one tick and uses the lower band when stepping down across an edge', () => {
    expect(stepPrice(rules, 'BIST', 249.9, 1)).toBe(250);
    expect(stepPrice(rules, 'BIST', 250, 1)).toBe(250.25);
    expect(stepPrice(rules, 'BIST', 250, -1)).toBe(249.9);
  });
});

describe('input and display', () => {
  it('reads Turkish and plain decimal input, refusing junk', () => {
    expect(parseDecimal('249,90')).toBe(249.9);
    expect(parseDecimal('1.000,50')).toBe(1000.5);
    expect(parseDecimal('249.90')).toBe(249.9);
    expect(parseDecimal('abc')).toBeNull();
    expect(parseDecimal('0')).toBeNull();
    expect(parseQuantity('1.500')).toBe(1500);
    expect(parseQuantity('1,5')).toBeNull();
  });

  it('reads a correctly grouped number as thousands and refuses ambiguous input', () => {
    expect(parseDecimal('1.000')).toBe(1000);
    expect(parseDecimal('12.500')).toBe(12500);
    expect(parseDecimal('1.234.567,25')).toBe(1234567.25);
    expect(parseDecimal('1000,5')).toBe(1000.5);
    expect(parseDecimal('1.5')).toBe(1.5);
    expect(parseDecimal('0.125')).toBe(0.125);
    expect(parseDecimal('1.2.3')).toBeNull();
    expect(parseDecimal('1.00,5')).toBeNull();
    expect(parseDecimal('1,000.50')).toBeNull();
    expect(parseDecimal('1,2,3')).toBeNull();
    expect(parseDecimal('12.50.0')).toBeNull();
    expect(parseQuantity('1.5')).toBeNull();
    expect(parseQuantity('1.2.3')).toBeNull();
    expect(parseQuantity('12.500')).toBe(12500);
    expect(parseQuantity('0012')).toBe(12);
  });

  it('formats money tr-TR with ₺ and $', () => {
    expect(formatMoney(1000000, 'TRY')).toBe('₺1.000.000,00');
    expect(formatMoney(50000, 'USD')).toBe('$50.000,00');
  });
});
