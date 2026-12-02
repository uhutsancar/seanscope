import { describe, expect, it } from 'vitest';
import { formatClock, isWeekendInDisplayZone, minutesInDisplayZone, sessionBands } from './sessionHours';

const band = (at: string, market: 'BIST' | 'ABD') => {
  const found = sessionBands(new Date(at)).find((item) => item.market === market);
  return found && `${formatClock(found.start)}–${formatClock(found.end)}`;
};

describe('sessionHours', () => {
  it('keeps BIST at 10.00–18.00 Istanbul time all year', () => {
    expect(band('2026-01-15T12:00:00Z', 'BIST')).toBe('10.00–18.00');
    expect(band('2026-07-15T12:00:00Z', 'BIST')).toBe('10.00–18.00');
  });

  it('follows New York daylight saving instead of a hard-coded offset', () => {
    expect(band('2026-01-15T12:00:00Z', 'ABD')).toBe('17.30–00.00');
    expect(band('2026-07-15T12:00:00Z', 'ABD')).toBe('16.30–23.00');
  });

  it('reads the clock and the weekday in Istanbul, not in the machine time zone', () => {
    expect(minutesInDisplayZone(new Date('2026-11-27T21:30:00Z'))).toBe(30);
    expect(isWeekendInDisplayZone(new Date('2026-11-27T21:30:00Z'))).toBe(true);
    expect(isWeekendInDisplayZone(new Date('2026-11-27T20:30:00Z'))).toBe(false);
  });
});
