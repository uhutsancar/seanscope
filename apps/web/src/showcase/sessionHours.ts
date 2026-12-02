const DISPLAY_ZONE = 'Europe/Istanbul';
const MINUTES_PER_DAY = 24 * 60;

interface SessionRule {
  market: 'BIST' | 'ABD';
  zone: string;
  open: number;
  close: number;
}

// Regular continuous sessions only (plan-00 §6); opening/closing auctions and extended hours are not simulated.
const SESSIONS: SessionRule[] = [
  { market: 'BIST', zone: 'Europe/Istanbul', open: 10 * 60, close: 18 * 60 },
  { market: 'ABD', zone: 'America/New_York', open: 9 * 60 + 30, close: 16 * 60 },
];

/** UTC offset of a zone at an instant, in minutes, read from Intl so daylight saving is never hand-coded. */
function zoneOffsetMinutes(timeZone: string, at: Date): number {
  const name =
    new Intl.DateTimeFormat('en-US', { timeZone, timeZoneName: 'shortOffset' })
      .formatToParts(at)
      .find((part) => part.type === 'timeZoneName')?.value ?? 'GMT';
  const match = /GMT([+-])(\d{1,2})(?::(\d{2}))?/.exec(name);
  if (!match) return 0;
  const minutes = Number(match[2]) * 60 + Number(match[3] ?? 0);
  return match[1] === '-' ? -minutes : minutes;
}

export interface SessionBand {
  market: SessionRule['market'];
  /** Minutes after local midnight in the display zone; `end` may pass 1440 when a session crosses midnight. */
  start: number;
  end: number;
  localOpen: number;
  localClose: number;
}

export function sessionBands(at: Date): SessionBand[] {
  const display = zoneOffsetMinutes(DISPLAY_ZONE, at);
  return SESSIONS.map((rule) => {
    const shift = display - zoneOffsetMinutes(rule.zone, at);
    const start = (((rule.open + shift) % MINUTES_PER_DAY) + MINUTES_PER_DAY) % MINUTES_PER_DAY;
    return {
      market: rule.market,
      start,
      end: start + (rule.close - rule.open),
      localOpen: rule.open,
      localClose: rule.close,
    };
  });
}

export function minutesInDisplayZone(at: Date): number {
  const total = at.getUTCHours() * 60 + at.getUTCMinutes() + zoneOffsetMinutes(DISPLAY_ZONE, at);
  return ((total % MINUTES_PER_DAY) + MINUTES_PER_DAY) % MINUTES_PER_DAY;
}

export function isWeekendInDisplayZone(at: Date): boolean {
  const day = new Intl.DateTimeFormat('en-US', { timeZone: DISPLAY_ZONE, weekday: 'short' }).format(at);
  return day === 'Sat' || day === 'Sun';
}

export const formatClock = (minutes: number) => {
  const wrapped = ((minutes % MINUTES_PER_DAY) + MINUTES_PER_DAY) % MINUTES_PER_DAY;
  return `${String(Math.floor(wrapped / 60)).padStart(2, '0')}.${String(wrapped % 60).padStart(2, '0')}`;
};

export { MINUTES_PER_DAY };
