import { useEffect, useMemo, useRef, useState } from 'react';
import { useAlerts } from '../../../alerts/api';
import { BarFeed, type FeedPhase } from '../../../live/barFeed';
import { liveBarSource } from '../../../live/barSource';
import { useFeedSurface } from '../../../live/feedStatus';
import { useTheme } from '../../../ui/theme';
import { DataStatus } from '../PanelParts';
import styles from '../ChartPanel.module.css';
import { AlertDraftDialog, type AlertDraft } from './AlertDraftDialog';
import { ChartDraftMenu, type DraftPoint } from './ChartDraftMenu';
import { ChartView, type ChartType } from './ChartView';
import { OhlcReadout } from './ohlcReadout';

interface LiveChartProps {
  instrumentId: string | null;
  symbol: string | undefined;
  market: string | undefined;
  interval: string;
  chartType: ChartType;
}

type ChartPhase = FeedPhase | 'empty';

const MESSAGES: Partial<Record<ChartPhase, string>> = {
  loading: 'Geçmiş yükleniyor…',
  error: 'Grafik verisi alınamadı. Birkaç saniye içinde yeniden denenecek.',
  empty: 'Bu periyotta henüz bar yok.',
};

/** Mounted once per panel; symbol, interval and type changes reconfigure it instead of rebuilding it. */
export function LiveChart({ instrumentId, symbol, market, interval, chartType }: LiveChartProps) {
  const host = useRef<HTMLDivElement>(null);
  const readoutHost = useRef<HTMLDivElement>(null);
  const engine = useRef<{ view: ChartView; feed: BarFeed } | null>(null);
  const [phase, setPhase] = useState<ChartPhase>('idle');
  const [draftPoint, setDraftPoint] = useState<DraftPoint | null>(null);
  const [alertDraft, setAlertDraft] = useState<AlertDraft | null>(null);
  const alerts = useAlerts().data;
  const alertPrices = useMemo(
    () =>
      (alerts ?? [])
        .filter((a) => a.instrumentId === instrumentId && a.state !== 'disabled')
        .map((a) => a.threshold),
    [alerts, instrumentId],
  );
  const theme = useTheme();
  const surface = useFeedSurface(market);

  useEffect(() => {
    const element = host.current;
    if (!element) return;
    const readout = readoutHost.current ? new OhlcReadout(readoutHost.current) : null;
    const view = new ChartView(
      element,
      { market: 'BIST', interval: '5m', chartType: 'candles' },
      () => {
        void feed.loadOlder();
      },
      readout,
    );
    const feed = new BarFeed(liveBarSource, view, (next) => {
      setPhase(next === 'ready' && feed.data.length === 0 ? 'empty' : next);
    });
    engine.current = { view, feed };
    const observer = new ResizeObserver(([entry]) => {
      if (!entry) return;
      const { width, height } = entry.contentRect;
      // A panel behind another tab is detached and measures 0×0: it stops drawing but keeps its subscription.
      if (width < 1 || height < 1) {
        feed.setVisible(false);
        return;
      }
      view.resize(Math.floor(width), Math.floor(height));
      feed.setVisible(true);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
      feed.dispose();
      view.dispose();
      engine.current = null;
    };
  }, []);

  useEffect(() => {
    const current = engine.current;
    if (!current) return;
    if (instrumentId === null) {
      current.feed.show(null, interval);
      return;
    }
    // Daily bars are labelled by the market's session date, so drawing waits until the market is known.
    if (market === undefined) return;
    current.view.configure({ market, interval, chartType }, current.feed.data);
    current.feed.show(instrumentId, interval);
  }, [instrumentId, market, interval, chartType]);

  useEffect(() => {
    const current = engine.current;
    current?.view.repaint(current.feed.data);
  }, [theme]);

  useEffect(() => {
    engine.current?.view.setAlertLines(alertPrices);
  }, [alertPrices]);

  const message =
    instrumentId === null ? 'Grafiği açmak için listeden ya da aramadan bir sembol seç.' : MESSAGES[phase];
  return (
    <div className={styles.canvas}>
      <div
        ref={host}
        className={styles.chart}
        data-idle={instrumentId === null || undefined}
        tabIndex={instrumentId === null ? undefined : 0}
        aria-label={
          instrumentId === null
            ? undefined
            : `${symbol ?? ''} grafiği. Shift+F10 ile son fiyattan emir taslağı.`
        }
        aria-keyshortcuts="Shift+F10"
        onContextMenu={(event) => {
          const price = engine.current?.view.priceAt(event.clientY) ?? null;
          if (price === null || instrumentId === null || market === undefined) return;
          event.preventDefault();
          setDraftPoint({ x: event.clientX, y: event.clientY, price });
        }}
        onKeyDown={(event) => {
          if (!(event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10'))) return;
          const close = engine.current?.feed.data.at(-1)?.close;
          if (close === undefined) return;
          event.preventDefault();
          const box = event.currentTarget.getBoundingClientRect();
          setDraftPoint({ x: box.left + box.width / 2, y: box.top + box.height / 2, price: Number(close) });
        }}
      />
      {draftPoint && instrumentId !== null && market !== undefined && (
        <ChartDraftMenu
          instrumentId={instrumentId}
          market={market}
          point={draftPoint}
          onAlert={(price) => {
            const last = engine.current?.feed.data.at(-1)?.close;
            setAlertDraft({
              instrumentId,
              symbol: symbol ?? '',
              price,
              lastPrice: last === undefined ? null : Number(last),
            });
          }}
          onClose={() => {
            setDraftPoint(null);
          }}
        />
      )}
      {alertDraft && (
        <AlertDraftDialog
          draft={alertDraft}
          onClose={() => {
            setAlertDraft(null);
          }}
        />
      )}
      <div className={styles.legend} hidden={instrumentId === null}>
        <div className={styles.legendTitle}>
          <span className={styles.legendSymbol}>{symbol ?? '…'}</span>
          <span>{interval}</span>
          <DataStatus label={surface.label} status={surface.status} />
        </div>
        <div ref={readoutHost} className={styles.readout} hidden />
      </div>
      {message && <p className={styles.message}>{message}</p>}
    </div>
  );
}
