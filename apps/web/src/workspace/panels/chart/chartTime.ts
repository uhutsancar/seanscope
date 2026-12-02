import { TickMarkType, type Time, type UTCTimestamp } from 'lightweight-charts';

/** The display zone; there is no per-user setting yet, so everyone reads Istanbul time (plan-03 §6). */
export const DISPLAY_ZONE = 'Europe/Istanbul';
const MARKET_ZONES: Record<string, string> = { BIST: 'Europe/Istanbul', US: 'America/New_York' };
const SECONDS_PER_HOUR = 3_600;

const partsFormats = new Map<string, Intl.DateTimeFormat>();
const offsets = new Map<string, number>();

function partsFormat(zone: string): Intl.DateTimeFormat {
  let format = partsFormats.get(zone);
  if (!format) {
    format = new Intl.DateTimeFormat('en-US', {
      timeZone: zone,
      hourCycle: 'h23',
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
      hour: 'numeric',
      minute: 'numeric',
      second: 'numeric',
    });
    partsFormats.set(zone, format);
  }
  return format;
}

/** Wall-clock time in a zone, written as if it were UTC. Offsets only change on the hour, so they are cached. */
function wallClockSeconds(utcSeconds: number, zone: string): number {
  const hour = Math.floor(utcSeconds / SECONDS_PER_HOUR);
  const key = `${zone}|${String(hour)}`;
  let offset = offsets.get(key);
  if (offset === undefined) {
    const parts = Object.fromEntries(
      partsFormat(zone)
        .formatToParts(new Date(hour * SECONDS_PER_HOUR * 1000))
        .map((part) => [part.type, Number(part.value)]),
    );
    const wall = Date.UTC(
      parts.year ?? 0,
      (parts.month ?? 1) - 1,
      parts.day ?? 1,
      parts.hour ?? 0,
      parts.minute ?? 0,
      parts.second ?? 0,
    );
    offset = wall / 1000 - hour * SECONDS_PER_HOUR;
    offsets.set(key, offset);
  }
  return utcSeconds + offset;
}

/**
 * Lightweight Charts lays out and labels timestamps as UTC. Shifting each one by its zone offset makes the axis read
 * Istanbul time; a daily bar becomes midnight of its session date in the instrument's own market.
 */
export function chartTime(utcSeconds: number, interval: string, market: string): UTCTimestamp {
  if (interval !== '1d') return wallClockSeconds(utcSeconds, DISPLAY_ZONE) as UTCTimestamp;
  const local = wallClockSeconds(utcSeconds, MARKET_ZONES[market] ?? DISPLAY_ZONE);
  return (local - (local % 86_400)) as UTCTimestamp;
}

const utc = (options: Intl.DateTimeFormatOptions) =>
  new Intl.DateTimeFormat('tr-TR', { ...options, timeZone: 'UTC' });
const YEAR = utc({ year: 'numeric' });
const MONTH = utc({ month: 'short' });
const DAY = utc({ day: 'numeric', month: 'short' });
const CLOCK = utc({ hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
const CLOCK_SECONDS = utc({ hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' });
const CROSSHAIR_DAY = utc({ day: 'numeric', month: 'short', year: 'numeric', weekday: 'short' });
const CROSSHAIR_TIME = utc({
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

const asDate = (time: Time) => new Date(typeof time === 'number' ? time * 1000 : 0);

export function tickMarkLabel(time: Time, type: TickMarkType): string {
  const date = asDate(time);
  switch (type) {
    case TickMarkType.Year:
      return YEAR.format(date);
    case TickMarkType.Month:
      return MONTH.format(date);
    case TickMarkType.DayOfMonth:
      return DAY.format(date);
    case TickMarkType.Time:
      return CLOCK.format(date);
    case TickMarkType.TimeWithSeconds:
      return CLOCK_SECONDS.format(date);
  }
}

export const crosshairLabel = (interval: string) => (time: Time) =>
  (interval === '1d' ? CROSSHAIR_DAY : CROSSHAIR_TIME).format(asDate(time));
