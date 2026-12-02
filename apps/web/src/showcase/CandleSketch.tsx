import { useMemo } from 'react';
import { previewSeries } from './previewSeries';
import styles from './CandleSketch.module.css';

interface CandleSketchProps {
  count: number;
  seed: number;
  width: number;
  height: number;
  volume?: boolean;
  /** Draws the series as a close line instead of candles. */
  line?: boolean;
}

const VOLUME_SHARE = 0.18;

/** An SVG rendering of the preview series; decorative, so the caller labels it. */
export function CandleSketch({
  count,
  seed,
  width,
  height,
  volume = false,
  line = false,
}: CandleSketchProps) {
  const candles = useMemo(() => previewSeries(count, seed), [count, seed]);
  const priceHeight = volume ? height * (1 - VOLUME_SHARE) : height;
  const highest = Math.max(...candles.map((c) => c.high));
  const lowest = Math.min(...candles.map((c) => c.low));
  const y = (price: number) => ((highest - price) / (highest - lowest)) * (priceHeight - 8) + 4;
  const step = width / count;
  const body = Math.max(1.5, step * 0.62);
  const last = candles[candles.length - 1];

  return (
    <svg
      className={styles.sketch}
      viewBox={`0 0 ${String(width)} ${String(height)}`}
      preserveAspectRatio="none"
      aria-hidden="true"
      focusable="false"
    >
      <g className={styles.series}>
        {line ? (
          <path
            className={styles.line}
            d={candles
              .map((c, i) => `${i === 0 ? 'M' : 'L'}${String(i * step + step / 2)} ${String(y(c.close))}`)
              .join('')}
          />
        ) : (
          candles.map((c, i) => {
            const x = i * step + step / 2;
            const rising = c.close >= c.open;
            return (
              <g key={i} className={rising ? styles.rise : styles.fall}>
                <line x1={x} x2={x} y1={y(c.high)} y2={y(c.low)} />
                <rect
                  x={x - body / 2}
                  width={body}
                  y={y(Math.max(c.open, c.close))}
                  height={Math.max(1, Math.abs(y(c.open) - y(c.close)))}
                />
              </g>
            );
          })
        )}
        {volume &&
          candles.map((c, i) => (
            <rect
              key={`v${String(i)}`}
              className={c.close >= c.open ? styles.volumeRise : styles.volumeFall}
              x={i * step + (step - body) / 2}
              width={body}
              y={height - c.volume * height * VOLUME_SHARE}
              height={c.volume * height * VOLUME_SHARE}
            />
          ))}
      </g>
      {last && <line className={styles.lastPrice} x1={0} x2={width} y1={y(last.close)} y2={y(last.close)} />}
    </svg>
  );
}
