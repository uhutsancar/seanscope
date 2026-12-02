import {
  createSeriesMarkers,
  type ISeriesApi,
  type ISeriesMarkersPluginApi,
  type SeriesType,
  type Time,
  type UTCTimestamp,
  type WhitespaceData,
} from 'lightweight-charts';
import type { BarGap } from '../../../live/barFeed';

const MAX_BLANKS_PER_GAP = 240;

/**
 * plan-06 §4: the chart spaces bars evenly, so a hole the backend has no bars for would vanish. Its missing
 * buckets are drawn as empty space and the first bar after it carries a "Veri yok" marker.
 */
export class GapMarks {
  private gaps: readonly BarGap[] = [];
  private markers: ISeriesMarkersPluginApi<Time> | null = null;

  set(gaps: readonly BarGap[]): void {
    this.gaps = gaps;
  }

  blanks(step: number, toChart: (seconds: number) => UTCTimestamp): WhitespaceData<UTCTimestamp>[] {
    const blanks: WhitespaceData<UTCTimestamp>[] = [];
    if (step <= 0) return blanks;
    for (const gap of this.gaps) {
      for (let t = gap.from + step, n = 0; t < gap.to && n < MAX_BLANKS_PER_GAP; t += step, n++) {
        blanks.push({ time: toChart(t) });
      }
    }
    return blanks;
  }

  draw(series: ISeriesApi<SeriesType>, toChart: (seconds: number) => UTCTimestamp, color: string): void {
    if (this.gaps.length === 0 && !this.markers) return;
    this.markers ??= createSeriesMarkers(series);
    this.markers.setMarkers(
      this.gaps.map((gap) => ({
        time: toChart(gap.to),
        position: 'aboveBar' as const,
        shape: 'square' as const,
        color,
        text: 'Veri yok',
      })),
    );
  }

  /** The price series is about to be replaced; the next draw attaches to the new one. */
  detach(): void {
    this.markers?.detach();
    this.markers = null;
  }
}
