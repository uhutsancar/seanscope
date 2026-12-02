import type { ReactNode } from 'react';
import { useInstrument, type Instrument } from '../../catalog/instruments';
import type { DataStatus as LiveStatus } from '../../live/messages';
import { cx } from '../../ui/cx';
import styles from './Panel.module.css';

interface PanelFrameProps {
  label: string;
  toolbar?: ReactNode;
  children: ReactNode;
}

export function PanelFrame({ label, toolbar, children }: PanelFrameProps) {
  return (
    <section className={styles.frame} aria-label={label}>
      {toolbar && <div className={styles.toolbar}>{toolbar}</div>}
      <div className={styles.body}>{children}</div>
    </section>
  );
}

export function MarketBadge({ market }: { market: Instrument['market'] }) {
  return <span className={styles.market}>{market}</span>;
}

interface DataStatusProps {
  label?: string;
  status?: LiveStatus;
}

/** The words carry the state; the dot only echoes it for a quick scan. */
export function DataStatus({ label = 'Veri yok', status = 'none' }: DataStatusProps) {
  return (
    <span className={styles.status} data-state={status} title={label}>
      <span className={styles.statusText}>{label}</span>
    </span>
  );
}

export function Spacer() {
  return <span className={styles.spacer} />;
}

/** The panel's symbol line; the heading holds only the ticker so it reads (and tests) cleanly. */
export function InstrumentIdentity({ instrumentId }: { instrumentId: string | null }) {
  const instrument = useInstrument(instrumentId);
  if (instrumentId === null) {
    return <h2 className={cx(styles.heading, styles.placeholderHeading)}>Sembol seçilmedi</h2>;
  }
  return (
    <div className={styles.identity}>
      <h2 className={styles.heading}>{instrument.data?.symbol ?? '…'}</h2>
      {instrument.data && (
        <>
          <MarketBadge market={instrument.data.market} />
          <span className={styles.name}>{instrument.data.name}</span>
        </>
      )}
    </div>
  );
}

interface SegmentedProps<T extends string> {
  legend: string;
  name: string;
  options: readonly T[];
  value: T;
  onChange: (value: T) => void;
  labels?: Partial<Record<T, string>>;
}

export function Segmented<T extends string>({
  legend,
  name,
  options,
  value,
  onChange,
  labels,
}: SegmentedProps<T>) {
  return (
    <fieldset className={styles.segmented}>
      <legend className="visually-hidden">{legend}</legend>
      {options.map((option) => (
        <label key={option} className={styles.segment}>
          <input
            type="radio"
            name={name}
            value={option}
            checked={option === value}
            onChange={() => {
              onChange(option);
            }}
          />
          {labels?.[option] ?? option}
        </label>
      ))}
    </fieldset>
  );
}

export function EmptyState({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className={styles.empty}>
      <p className={styles.emptyTitle}>{title}</p>
      {children && <p>{children}</p>}
    </div>
  );
}
