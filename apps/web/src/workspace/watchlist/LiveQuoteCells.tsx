import { useLayoutEffect, useRef } from 'react';
import { directionOf, formatChange, formatPrice } from '../../live/format';
import { surfaceLabel } from '../../live/messages';
import { useLiveQuote } from '../../live/quoteStore';
import { DataStatus } from '../panels/PanelParts';
import styles from './Watchlist.module.css';

const FLASH_MS = 650;
const REDUCED_MOTION = '(prefers-reduced-motion: reduce)';

/**
 * Last, change and state for one row. The tick flash is a Web Animation on an overlay's opacity, started from the
 * price change itself: it adds no React state and no extra render.
 */
export function LiveQuoteCells({ instrumentId, market }: { instrumentId: string; market: string }) {
  const { quote, status } = useLiveQuote(instrumentId, market);
  const last = quote?.last ?? null;
  const flash = useRef<HTMLSpanElement>(null);
  const previous = useRef(last);

  useLayoutEffect(() => {
    const before = previous.current;
    previous.current = last;
    const overlay = flash.current;
    if (before === null || last === null || before === last || !overlay) return;
    if (window.matchMedia(REDUCED_MOTION).matches) return;
    overlay.dataset.direction = Number(last) > Number(before) ? 'rise' : 'fall';
    overlay.animate([{ opacity: 0.5 }, { opacity: 0 }], { duration: FLASH_MS, easing: 'ease-out' });
  }, [last]);

  return (
    <>
      <span role="gridcell" className={styles.price}>
        <span ref={flash} className={styles.flash} aria-hidden="true" />
        <span className={styles.number} data-live={quote ? '' : undefined}>
          {formatPrice(last)}
        </span>
      </span>
      <span role="gridcell" className={styles.number} data-direction={directionOf(quote?.changePct)}>
        {formatChange(quote?.changePct)}
      </span>
      <span role="gridcell" className={styles.statusCell}>
        <DataStatus label={surfaceLabel(quote?.feed, status)} status={status} />
      </span>
    </>
  );
}
