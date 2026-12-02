import {
  createChart,
  LineSeries,
  type IChartApi,
  type ISeriesApi,
  type UTCTimestamp,
} from 'lightweight-charts';
import { useEffect, useRef } from 'react';
import { useFeedSurface } from '../../../live/feedStatus';
import { timeText, usePriceSamples } from '../../../providers/api';
import { useTheme } from '../../../ui/theme';
import { DataStatus } from '../PanelParts';
import styles from '../ChartPanel.module.css';
import { readPalette } from './chartPalette';

interface SampledPriceChartProps {
  instrumentId: string;
  symbol: string | undefined;
}

/**
 * plan-05 §3: BIST in apinoktam mode has no real candle history and synthetic bars are not mixed in. The chart
 * says so and draws only the sampled snapshot prices as a labelled line.
 */
export function SampledPriceChart({ instrumentId, symbol }: SampledPriceChartProps) {
  const host = useRef<HTMLDivElement>(null);
  const series = useRef<{ chart: IChartApi; line: ISeriesApi<'Line'> } | null>(null);
  const samples = usePriceSamples(instrumentId);
  const surface = useFeedSurface('BIST');
  const theme = useTheme();

  useEffect(() => {
    const element = host.current;
    if (!element) return;
    const palette = readPalette(element);
    const chart = createChart(element, {
      autoSize: true,
      layout: {
        background: { color: palette.background },
        textColor: palette.text,
        fontFamily: palette.fontFamily,
      },
      grid: { vertLines: { color: palette.grid }, horzLines: { color: palette.grid } },
      timeScale: { timeVisible: true, borderColor: palette.border },
      rightPriceScale: { borderColor: palette.border },
    });
    const line = chart.addSeries(LineSeries, { color: palette.line, lineWidth: 2 });
    series.current = { chart, line };
    return () => {
      chart.remove();
      series.current = null;
    };
  }, [theme]);

  useEffect(() => {
    series.current?.line.setData(
      (samples.data ?? []).map((sample) => ({
        time: sample.time as UTCTimestamp,
        value: Number(sample.price),
      })),
    );
  }, [samples.data, theme]);

  const last = samples.data?.at(-1);
  return (
    <div className={styles.canvas}>
      <div
        ref={host}
        className={styles.chart}
        aria-label={`${symbol ?? ''} örneklenmiş fiyat çizgisi`}
        role="img"
      />
      <div className={styles.legend}>
        <span className={styles.legendSymbol}>{symbol ?? '…'}</span>
        <span>Örneklenmiş fiyat çizgisi</span>
        <DataStatus label={surface.label} status={surface.status} />
        <span>Veri: {timeText(last ? last.time * 1000 : surface.feed?.lastDataAt)}</span>
        <span>Son istek: {timeText(surface.feed?.lastSuccessAt)}</span>
      </div>
      <p className={styles.message}>Gerçek BIST mum geçmişi kullanılamıyor.</p>
    </div>
  );
}
