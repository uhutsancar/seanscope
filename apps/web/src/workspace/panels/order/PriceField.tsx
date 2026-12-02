import styles from '../OrderEntryPanel.module.css';

interface PriceFieldProps {
  id: string;
  value: string;
  tickLabel: string | null;
  offTick: boolean;
  onChange: (value: string) => void;
  onStep: (direction: 1 | -1) => void;
}

/** Steps by the price band's tick (buttons or arrow keys); an off-tick value is flagged, never silently rounded. */
export function PriceField({ id, value, tickLabel, offTick, onChange, onStep }: PriceFieldProps) {
  const hintId = `${id}-tick`;
  return (
    <div className={styles.field}>
      <label htmlFor={id}>Limit fiyat</label>
      <div className={styles.stepper}>
        <button
          type="button"
          className={styles.step}
          aria-label="Fiyatı bir adım azalt"
          onClick={() => {
            onStep(-1);
          }}
        >
          −
        </button>
        <input
          id={id}
          className={styles.input}
          inputMode="decimal"
          autoComplete="off"
          value={value}
          aria-invalid={offTick || undefined}
          aria-describedby={hintId}
          onChange={(event) => {
            onChange(event.target.value);
          }}
          onKeyDown={(event) => {
            if (event.key !== 'ArrowUp' && event.key !== 'ArrowDown') return;
            event.preventDefault();
            onStep(event.key === 'ArrowUp' ? 1 : -1);
          }}
        />
        <button
          type="button"
          className={styles.step}
          aria-label="Fiyatı bir adım artır"
          onClick={() => {
            onStep(1);
          }}
        >
          +
        </button>
      </div>
      <p id={hintId} className={offTick ? styles.warning : styles.hint} role={offTick ? 'alert' : undefined}>
        {offTick
          ? `Fiyat ${tickLabel ?? 'fiyat'} adımına uymuyor; emir bu fiyatla gönderilemez.`
          : tickLabel && `Fiyat adımı ${tickLabel}`}
      </p>
    </div>
  );
}
