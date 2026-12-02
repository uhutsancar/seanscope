import { cx } from './cx';
import styles from './Brand.module.css';

export const PRODUCT_NAME = 'Seanscope';

/** A lens with two candles cut out of it: the session, seen through a scope. Drawn on a 32px grid. */
export const MARK_PATH =
  'M16 2a14 14 0 1 1 0 28a14 14 0 1 1 0-28Z' +
  'M11 7h2v3h2v9h-2v4h-2v-4h-2v-9h2Z' +
  'M19 11h2v3h2v8h-2v3h-2v-3h-2v-8h2Z';

export function BrandMark({ className }: { className?: string | undefined }) {
  return (
    <svg className={cx(styles.mark, className)} viewBox="0 0 32 32" aria-hidden="true" focusable="false">
      <path d={MARK_PATH} fillRule="evenodd" />
    </svg>
  );
}

export function Brand({ size = 'md' }: { size?: 'sm' | 'md' | 'lg' }) {
  return (
    <span className={cx(styles.brand, styles[size])} aria-label={PRODUCT_NAME} role="img">
      <BrandMark />
      <span className={styles.wordmark} aria-hidden="true">
        seanscope
      </span>
    </span>
  );
}
