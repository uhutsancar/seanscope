import { useEffect, useState } from 'react';
import { cx } from '../ui/cx';
import styles from './SessionClock.module.css';
import {
  formatClock,
  isWeekendInDisplayZone,
  MINUTES_PER_DAY,
  minutesInDisplayZone,
  sessionBands,
} from './sessionHours';

const TICK_HOURS = [0, 3, 6, 9, 12, 15, 18, 21];
const REFRESH_MS = 30_000;
const percent = (minutes: number) => `${String((minutes / MINUTES_PER_DAY) * 100)}%`;

function useNow(refreshMs: number): Date {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => {
      setNow(new Date());
    }, refreshMs);
    return () => {
      window.clearInterval(timer);
    };
  }, [refreshMs]);
  return now;
}

/** Both markets' regular sessions on one 24-hour line in Istanbul time, with a marker for now. */
export function SessionClock({ className }: { className?: string }) {
  const now = useNow(REFRESH_MS);
  const bands = sessionBands(now);
  const current = minutesInDisplayZone(now);
  const weekend = isWeekendInDisplayZone(now);

  return (
    <div className={cx(styles.clock, className)}>
      <dl className={styles.legend}>
        {bands.map((band) => (
          <div key={band.market} className={styles.legendItem}>
            <dt>{band.market}</dt>
            <dd>
              <span className={styles.time}>
                {formatClock(band.start)} ile {formatClock(band.end)}
              </span>
              {band.market === 'ABD' && (
                <span className={styles.local}>
                  New York saatiyle {formatClock(band.localOpen)} ile {formatClock(band.localClose)}
                </span>
              )}
            </dd>
          </div>
        ))}
      </dl>
      <div className={styles.track} aria-hidden="true">
        {TICK_HOURS.map((hour) => (
          <span key={hour} className={styles.tick} style={{ left: percent(hour * 60) }}>
            {String(hour).padStart(2, '0')}
          </span>
        ))}
        {bands.map((band) => (
          <span
            key={band.market}
            className={cx(styles.band, band.market === 'BIST' ? styles.bist : styles.us)}
            style={{
              left: percent(band.start),
              width: percent(Math.min(band.end, MINUTES_PER_DAY) - band.start),
            }}
          />
        ))}
        <span className={styles.now} style={{ left: percent(current) }}>
          <span className={styles.nowLabel}>{formatClock(current)}</span>
        </span>
      </div>
      <p className={styles.note}>
        {weekend ? 'Hafta sonu: iki piyasada da işlem yok. ' : ''}Saatler İstanbul saatiyle; yaz saati
        geçişleri hesaba katılır, resmî tatiller bu çizgide gösterilmez.
      </p>
    </div>
  );
}
