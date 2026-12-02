import {
  AreaSeries,
  BarSeries,
  CandlestickSeries,
  LineSeries,
  LineStyle,
  type IChartApi,
  type ISeriesApi,
  type OhlcData,
  type PriceFormat,
  type SingleValueData,
  type UTCTimestamp,
  type WhitespaceData,
} from 'lightweight-charts';
import type { Bar } from '../../../live/messages';
import type { ChartPalette } from './chartPalette';

export type ChartType = 'candles' | 'hollow' | 'bars' | 'line' | 'area';

export type PriceSeries =
  | { kind: 'ohlc'; api: ISeriesApi<'Candlestick'> | ISeriesApi<'Bar'> }
  | { kind: 'value'; api: ISeriesApi<'Line'> | ISeriesApi<'Area'> };

type Blank = WhitespaceData<UTCTimestamp>;
const LINE_WIDTH = 2;
const TRANSPARENT = 'rgba(0, 0, 0, 0)';

export function addPriceSeries(
  chart: IChartApi,
  type: ChartType,
  palette: ChartPalette,
  priceFormat: PriceFormat,
) {
  const common = { priceFormat, priceLineWidth: 1 as const, priceLineStyle: LineStyle.Dotted };
  const colors = seriesColors(type, palette);
  switch (type) {
    case 'line':
      return {
        kind: 'value',
        api: chart.addSeries(LineSeries, { ...common, ...colors, lineWidth: LINE_WIDTH }, 0),
      } as const;
    case 'area':
      return {
        kind: 'value',
        api: chart.addSeries(AreaSeries, { ...common, ...colors, lineWidth: LINE_WIDTH }, 0),
      } as const;
    case 'bars':
      return {
        kind: 'ohlc',
        api: chart.addSeries(BarSeries, { ...common, ...colors, thinBars: false }, 0),
      } as const;
    case 'candles':
    case 'hollow':
      return { kind: 'ohlc', api: chart.addSeries(CandlestickSeries, { ...common, ...colors }, 0) } as const;
  }
}

/** Hollow candles follow the usual convention: a rising bar is drawn as an outline, a falling one filled. */
export function seriesColors(type: ChartType, palette: ChartPalette) {
  const { rise, fall, line, areaTop, areaBottom } = palette;
  switch (type) {
    case 'line':
      return { color: line };
    case 'area':
      return { lineColor: line, topColor: areaTop, bottomColor: areaBottom };
    case 'bars':
      return { upColor: rise, downColor: fall };
    case 'candles':
    case 'hollow':
      return {
        upColor: type === 'hollow' ? TRANSPARENT : rise,
        downColor: fall,
        borderUpColor: rise,
        borderDownColor: fall,
        wickUpColor: rise,
        wickDownColor: fall,
      };
  }
}

const ohlc = (bar: Bar, time: UTCTimestamp): OhlcData<UTCTimestamp> => ({
  time,
  open: Number(bar.open),
  high: Number(bar.high),
  low: Number(bar.low),
  close: Number(bar.close),
});

const value = (bar: Bar, time: UTCTimestamp): SingleValueData<UTCTimestamp> => ({
  time,
  value: Number(bar.close),
});

export function setSeriesData(
  series: PriceSeries,
  bars: readonly Bar[],
  time: (bar: Bar) => UTCTimestamp,
  withBlanks: <T extends { time: UTCTimestamp }>(points: T[]) => (T | Blank)[],
): void {
  if (series.kind === 'ohlc') series.api.setData(withBlanks(bars.map((bar) => ohlc(bar, time(bar)))));
  else series.api.setData(withBlanks(bars.map((bar) => value(bar, time(bar)))));
}

export function updateSeries(series: PriceSeries, bar: Bar, time: UTCTimestamp, historical: boolean): void {
  if (series.kind === 'ohlc') series.api.update(ohlc(bar, time), historical);
  else series.api.update(value(bar, time), historical);
}
