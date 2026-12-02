import { CandleSketch } from '../showcase/CandleSketch';
import { cx } from '../ui/cx';
import styles from './Visuals.module.css';

function Head({ title, group }: { title: string; group?: string }) {
  return (
    <div className={styles.head}>
      <span>{title}</span>
      {group && <span className={styles.badge}>{group}</span>}
    </div>
  );
}

function Lines({ count }: { count: number }) {
  return (
    <div className={styles.lines}>
      {Array.from({ length: count }, (_, index) => (
        <span key={index} />
      ))}
    </div>
  );
}

export function LayoutVisual() {
  return (
    <div
      className={styles.board}
      role="img"
      aria-label="Bir panel sürüklenip grafiğin sağına bırakılıyor; bırakılacak alan vurgulu."
    >
      <div className={cx(styles.pane, styles.watch)}>
        <Head title="Takip listesi" />
        <Lines count={6} />
      </div>
      <div className={cx(styles.pane, styles.chart)}>
        <Head title="Grafik 15m" />
        <div className={styles.plot}>
          <CandleSketch count={36} seed={21} width={360} height={170} />
        </div>
        <div className={styles.drop}>Sağına bırak</div>
      </div>
      <div className={cx(styles.pane, styles.account)}>
        <Head title="Pozisyonlar" />
        <Lines count={2} />
      </div>
      <div className={cx(styles.pane, styles.ghost)}>
        <Head title="Varlık detayı" />
        <Lines count={3} />
      </div>
    </div>
  );
}

export function LinkVisual() {
  return (
    <div
      className={styles.link}
      role="img"
      aria-label="Takip listesinde AAPL seçili; A grubundaki iki grafik de AAPL gösteriyor, biri 5 dakikalık, diğeri günlük."
    >
      <div className={cx(styles.pane, styles.linkList)}>
        <Head title="Takip listesi" group="A" />
        {['THYAO', 'GARAN', 'AAPL', 'NVDA'].map((symbol) => (
          <div key={symbol} className={cx(styles.linkRow, symbol === 'AAPL' && styles.linkRowOn)}>
            {symbol}
          </div>
        ))}
      </div>
      <svg className={styles.wires} viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
        <path d="M0 58 C 40 58, 50 24, 100 24" />
        <path d="M0 58 C 40 58, 50 78, 100 78" />
      </svg>
      <div className={styles.linkCharts}>
        <div className={styles.pane}>
          <Head title="AAPL 5m" group="A" />
          <div className={styles.plotSmall}>
            <CandleSketch count={28} seed={3} width={240} height={80} />
          </div>
        </div>
        <div className={styles.pane}>
          <Head title="AAPL 1d" group="A" />
          <div className={styles.plotSmall}>
            <CandleSketch count={28} seed={8} width={240} height={80} line />
          </div>
        </div>
      </div>
    </div>
  );
}

export function PopoutVisual() {
  return (
    <div
      className={styles.popout}
      role="img"
      aria-label="Ana pencerenin yanında, bir grafik grubunu taşıyan ikinci bir pencere."
    >
      <div className={cx(styles.frame, styles.mainFrame)}>
        <div className={styles.frameBar}>Ana pencere</div>
        <div className={styles.frameGrid}>
          <span />
          <span />
          <span />
        </div>
      </div>
      <div className={cx(styles.frame, styles.sideFrame)}>
        <div className={styles.frameBar}>Ayrı pencere</div>
        <div className={styles.plotTall}>
          <CandleSketch count={30} seed={17} width={260} height={150} volume />
        </div>
      </div>
    </div>
  );
}
