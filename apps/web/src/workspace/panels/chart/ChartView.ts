import {
  createChart,
  CrosshairMode,
  HistogramSeries,
  LineStyle,
  type ChartOptions,
  type DeepPartial,
  type HistogramData,
  type IChartApi,
  type IPriceLine,
  type ISeriesApi,
  type LogicalRange,
  type MouseEventParams,
  type UTCTimestamp,
} from 'lightweight-charts';
import { INTERVAL_SECONDS, type BarGap, type BarSink } from '../../../live/barFeed';
import { priceDigits } from '../../../live/format';
import type { Bar } from '../../../live/messages';
import { readPalette, type ChartPalette } from './chartPalette';
import { chartTime, crosshairLabel, tickMarkLabel } from './chartTime';
import { GapMarks } from './gapMarks';
import { BarIndex, OhlcReadout } from './ohlcReadout';
import {
  addPriceSeries,
  seriesColors,
  setSeriesData,
  updateSeries,
  type ChartType,
  type PriceSeries,
} from './priceSeries';

export type { ChartType } from './priceSeries';

export interface ChartViewSettings {
  market: string;
  interval: string;
  chartType: ChartType;
}

const PRICE_PANE_STRETCH = 0.78;
const VOLUME_PANE_STRETCH = 0.22;
/** Scrolling to within this many bars of the oldest one asks for the page before it. */
const OLDER_PAGE_TRIGGER_BARS = 30;
const RIGHT_OFFSET_BARS = 6;

const volumeFormat = new Intl.NumberFormat('tr-TR', { notation: 'compact', maximumFractionDigits: 1 });

/** The Lightweight Charts side of a chart panel: a price series above a volume pane, drawn from Bar messages. */
export class ChartView implements BarSink {
  private readonly chart: IChartApi;
  private readonly volume: ISeriesApi<'Histogram'>;
  private price: PriceSeries;
  private palette: ChartPalette;
  private digits = 2;
  private drawnCount = 0;
  private drawnLast: number | null = null;
  private alertPrices: readonly number[] = [];
  private readonly gapMarks = new GapMarks();
  private alertLines: IPriceLine[] = [];
  private readonly index = new BarIndex();
  private hoverTime: number | undefined;

  constructor(
    private readonly container: HTMLElement,
    private settings: ChartViewSettings,
    private readonly onNearOldest: () => void,
    private readonly readout: OhlcReadout | null = null,
  ) {
    this.palette = readPalette(container);
    this.chart = createChart(container, this.chartOptions());
    this.price = this.addPriceSeries();
    this.volume = this.chart.addSeries(
      HistogramSeries,
      {
        priceFormat: { type: 'custom', formatter: (value: number) => volumeFormat.format(value), minMove: 1 },
        priceLineVisible: false,
        lastValueVisible: false,
      },
      1,
    );
    const [pricePane, volumePane] = this.chart.panes();
    pricePane?.setStretchFactor(PRICE_PANE_STRETCH);
    volumePane?.setStretchFactor(VOLUME_PANE_STRETCH);
    this.chart.timeScale().subscribeVisibleLogicalRangeChange(this.onRange);
    this.chart.subscribeCrosshairMove(this.onCrosshair);
  }

  setGaps(gaps: readonly BarGap[]): void {
    this.gapMarks.set(gaps);
  }

  setData(bars: readonly Bar[]): void {
    const last = bars.at(-1);
    if (last) this.useDigits(priceDigits(Number(last.close)));
    const toChart = (seconds: number) => chartTime(seconds, this.settings.interval, this.settings.market);
    const blanks = this.gapMarks.blanks(INTERVAL_SECONDS[this.settings.interval] ?? 0, toChart);
    const withBlanks = <T extends { time: UTCTimestamp }>(points: T[]) =>
      blanks.length === 0 ? points : [...points, ...blanks].sort((a, b) => a.time - b.time);
    setSeriesData(this.price, bars, (bar) => this.time(bar), withBlanks);
    this.volume.setData(withBlanks(bars.map((bar) => this.volumeBar(bar))));
    this.gapMarks.draw(this.price.api, toChart, this.palette.marker);
    this.index.reset(bars.map((bar) => [this.time(bar), bar] as const));
    this.showReadout();
    this.describe(bars.length, last?.time ?? null);
  }

  update(bar: Bar, historical: boolean): void {
    const time = this.time(bar);
    updateSeries(this.price, bar, time, historical);
    this.volume.update(this.volumeBar(bar), historical);
    this.index.put(time, bar);
    if (this.hoverTime === undefined) this.showReadout();
    if (this.drawnLast === null || bar.time > this.drawnLast) this.describe(this.drawnCount + 1, bar.time);
  }

  /** Interval, market or chart type changed: reformat the axis and, for a new type, swap the price series. */
  configure(settings: ChartViewSettings, bars: readonly Bar[]): void {
    const typeChanged = settings.chartType !== this.settings.chartType;
    this.settings = settings;
    this.chart.applyOptions(this.timeOptions());
    if (typeChanged) {
      this.gapMarks.detach();
      // A pane disappears with its last series, so the new series goes in before the old one leaves.
      const previous = this.price.api;
      this.price = this.addPriceSeries();
      this.chart.removeSeries(previous);
      this.alertLines = [];
      this.drawAlertLines();
      this.setData(bars);
    }
  }

  /** plan-06 §1: every alert set on the shown instrument is a dashed horizontal line. */
  setAlertLines(prices: readonly number[]): void {
    this.alertPrices = prices;
    this.drawAlertLines();
  }

  /** The tokens change with the theme; colours are read again and per-bar volume colours redrawn. */
  repaint(bars: readonly Bar[]): void {
    this.palette = readPalette(this.container);
    this.chart.applyOptions(this.chartOptions());
    this.price.api.applyOptions(this.priceSeriesColors());
    this.volume.setData(bars.map((bar) => this.volumeBar(bar)));
    this.drawAlertLines();
  }

  /** The price under a viewport y coordinate, or null when it falls outside the price pane (the volume pane is below). */
  priceAt(clientY: number): number | null {
    const y = clientY - this.container.getBoundingClientRect().top;
    const pricePane = this.chart.panes()[0];
    if (!pricePane || y < 0 || y > pricePane.getHeight()) return null;
    const price = this.price.api.coordinateToPrice(y);
    return price === null ? null : Number(price);
  }

  resize(width: number, height: number): void {
    this.chart.resize(width, height);
  }

  dispose(): void {
    this.chart.timeScale().unsubscribeVisibleLogicalRangeChange(this.onRange);
    this.chart.unsubscribeCrosshairMove(this.onCrosshair);
    this.chart.remove();
  }

  /** What is drawn, as attributes on the host: lets a browser test prove a reconnect left no hole in the series. */
  private describe(count: number, last: number | null): void {
    this.drawnCount = count;
    this.drawnLast = last;
    this.container.dataset.barCount = String(count);
    this.container.dataset.lastBar = last === null ? '' : String(last);
  }

  private drawAlertLines(): void {
    for (const line of this.alertLines) this.price.api.removePriceLine(line);
    this.alertLines = this.alertPrices.map((price) =>
      this.price.api.createPriceLine({
        price,
        color: this.palette.marker,
        lineStyle: LineStyle.Dashed,
        lineWidth: 1,
        axisLabelVisible: true,
        title: 'Alarm',
      }),
    );
  }

  private readonly onRange = (range: LogicalRange | null) => {
    if (range && range.from < OLDER_PAGE_TRIGGER_BARS) this.onNearOldest();
  };

  private readonly onCrosshair = (event: MouseEventParams) => {
    this.hoverTime = typeof event.time === 'number' ? event.time : undefined;
    this.showReadout();
  };

  private showReadout(): void {
    this.readout?.show(this.index.at(this.hoverTime), this.digits);
  }

  private addPriceSeries(): PriceSeries {
    return addPriceSeries(this.chart, this.settings.chartType, this.palette, this.priceFormat());
  }

  private priceSeriesColors() {
    return seriesColors(this.settings.chartType, this.palette);
  }

  private priceFormat() {
    const format = new Intl.NumberFormat('tr-TR', {
      minimumFractionDigits: this.digits,
      maximumFractionDigits: this.digits,
    });
    return {
      type: 'custom' as const,
      formatter: (value: number) => format.format(value),
      minMove: 10 ** -this.digits,
    };
  }

  private useDigits(digits: number): void {
    if (digits === this.digits) return;
    this.digits = digits;
    this.price.api.applyOptions({ priceFormat: this.priceFormat() });
  }

  private chartOptions(): DeepPartial<ChartOptions> {
    const { background, text, grid, border, crosshair, crosshairLabel, fontFamily } = this.palette;
    const hair = {
      color: crosshair,
      labelBackgroundColor: crosshairLabel,
      style: LineStyle.Dashed,
      width: 1 as const,
    };
    return {
      autoSize: false,
      layout: {
        background: { color: background },
        textColor: text,
        fontFamily,
        fontSize: 11,
        attributionLogo: true,
        panes: { separatorColor: border, separatorHoverColor: crosshair },
      },
      grid: { vertLines: { visible: false }, horzLines: { color: grid } },
      rightPriceScale: { borderVisible: false, scaleMargins: { top: 0.12, bottom: 0.08 } },
      crosshair: { mode: CrosshairMode.Normal, vertLine: hair, horzLine: hair },
      ...this.timeOptions(),
    };
  }

  private timeOptions(): DeepPartial<ChartOptions> {
    const daily = this.settings.interval === '1d';
    return {
      localization: { locale: 'tr-TR', timeFormatter: crosshairLabel(this.settings.interval) },
      timeScale: {
        borderVisible: false,
        timeVisible: !daily,
        secondsVisible: false,
        rightOffset: RIGHT_OFFSET_BARS,
        tickMarkFormatter: tickMarkLabel,
      },
    };
  }

  private time(bar: Bar): UTCTimestamp {
    return chartTime(bar.time, this.settings.interval, this.settings.market);
  }

  private volumeBar(bar: Bar): HistogramData<UTCTimestamp> {
    const rising = Number(bar.close) >= Number(bar.open);
    return {
      time: this.time(bar),
      value: Number(bar.volume),
      color: rising ? this.palette.riseVolume : this.palette.fallVolume,
    };
  }
}
