import { BrandMark } from '../ui/Brand';
import { cx } from '../ui/cx';
import { CandleSketch } from './CandleSketch';
import styles from './TerminalPreview.module.css';

// Illustrative figures for the picture only; the caption says so.
const ROWS = [
  { symbol: 'THYAO', market: 'BIST', last: '312,75', change: '+1,42' },
  { symbol: 'GARAN', market: 'BIST', last: '128,40', change: '−0,63' },
  { symbol: 'ASELS', market: 'BIST', last: '142,10', change: '+2,15' },
  { symbol: 'AAPL', market: 'US', last: '231,18', change: '+0,58' },
  { symbol: 'NVDA', market: 'US', last: '141,05', change: '−1,12' },
  { symbol: 'MSFT', market: 'US', last: '422,90', change: '+0,21' },
  { symbol: 'KCHOL', market: 'BIST', last: '186,30', change: '+0,37' },
];

function PanelHead({ title, group }: { title: string; group?: string }) {
  return (
    <div className={styles.head}>
      <span>{title}</span>
      {group && <span className={styles.group}>{group}</span>}
    </div>
  );
}

export function TerminalPreview({ className }: { className?: string }) {
  return (
    <figure className={cx(styles.preview, className)}>
      <div
        className={styles.window}
        role="img"
        aria-label="Seanscope çalışma alanı örneği: solda takip listesi, ortada mum grafiği, sağda emir formu, altta hesap sekmeleri."
      >
        <div className={styles.bar}>
          <BrandMark className={styles.mark} />
          <span className={cx(styles.tab, styles.tabActive)}>
            <b>1</b> Ana çalışma alanı
          </span>
          <span className={styles.tab}>
            <b>2</b> Bankalar
          </span>
          <span className={styles.search}>Sembol ara</span>
          <span className={styles.add}>+ Modül ekle</span>
        </div>
        <div className={styles.board}>
          <div className={cx(styles.panel, styles.watch)}>
            <PanelHead title="Takip listesi" group="A" />
            {ROWS.map((row, index) => (
              <div key={row.symbol} className={cx(styles.row, index === 3 && styles.selected)}>
                <span className={styles.symbol}>{row.symbol}</span>
                <span className={styles.market}>{row.market}</span>
                <span className={styles.num}>{row.last}</span>
                <span className={cx(styles.num, row.change.startsWith('+') ? styles.up : styles.down)}>
                  {row.change}
                </span>
              </div>
            ))}
          </div>
          <div className={cx(styles.panel, styles.chart)}>
            <PanelHead title="AAPL 5m" group="A" />
            <div className={styles.plot}>
              <CandleSketch count={64} seed={11} width={640} height={300} volume />
            </div>
          </div>
          <div className={cx(styles.panel, styles.side)}>
            <PanelHead title="Emir formu" group="A" />
            <div className={styles.ticket}>
              <div className={styles.sides}>
                <span className={styles.buy}>Al</span>
                <span>Sat</span>
              </div>
              <span className={styles.field}>Adet</span>
              <span className={styles.field}>Limit fiyat</span>
              <span className={styles.submit}>Sanal emir gönder</span>
            </div>
          </div>
          <div className={cx(styles.panel, styles.daily)}>
            <PanelHead title="AAPL 1d" group="A" />
            <div className={styles.plot}>
              <CandleSketch count={40} seed={5} width={320} height={120} line />
            </div>
          </div>
          <div className={cx(styles.panel, styles.account)}>
            <div className={styles.accountTabs}>
              <span className={styles.accountActive}>Açık emirler</span>
              <span>Pozisyonlar</span>
              <span>Gerçekleşmeler</span>
              <span>Bakiye</span>
            </div>
          </div>
        </div>
      </div>
      <figcaption className={styles.caption}>Örnek görünüm, sentetik veri</figcaption>
    </figure>
  );
}
