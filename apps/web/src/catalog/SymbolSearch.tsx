import { useState, type KeyboardEvent, type Ref } from 'react';
import { cx } from '../ui/cx';
import { Icon } from '../ui/Icon';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import { useInstrumentSearch, type Instrument } from './instruments';
import styles from './SymbolSearch.module.css';

const QUERY_DELAY_MS = 150;

interface SymbolSearchProps {
  id: string;
  label: string;
  placeholder: string;
  onPick: (instrument: Instrument) => void;
  /** `overlay` floats the results (top bar); `inline` pushes content down so a panel never clips them. */
  variant: 'overlay' | 'inline';
  shortcut?: string;
  inputRef?: Ref<HTMLInputElement>;
}

export function SymbolSearch({
  id,
  label,
  placeholder,
  onPick,
  variant,
  shortcut,
  inputRef,
}: SymbolSearchProps) {
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const search = useInstrumentSearch(useDebouncedValue(text, QUERY_DELAY_MS));
  const results = open && text.trim().length > 0 ? (search.data ?? []) : [];
  const activeIndex = Math.min(active, results.length - 1);
  const listId = `${id}-results`;

  const pick = (instrument: Instrument) => {
    onPick(instrument);
    setText('');
    setActive(0);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key];
    if (step !== undefined && results.length > 0) {
      event.preventDefault();
      setActive((activeIndex + step + results.length) % results.length);
    } else if (event.key === 'Enter' && results[activeIndex]) {
      event.preventDefault();
      pick(results[activeIndex]);
    } else if (event.key === 'Escape') {
      if (text) setText('');
      else event.currentTarget.blur();
    }
  };

  return (
    <div className={cx(styles.search, styles[variant])}>
      <label className="visually-hidden" htmlFor={id}>
        {label}
      </label>
      <Icon name="search" className={styles.glass} />
      <input
        ref={inputRef}
        id={id}
        className={styles.input}
        type="search"
        role="combobox"
        aria-expanded={results.length > 0}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={results[activeIndex] ? `${listId}-${String(activeIndex)}` : undefined}
        autoComplete="off"
        spellCheck={false}
        placeholder={placeholder}
        value={text}
        onChange={(event) => {
          setText(event.target.value);
          setActive(0);
          setOpen(true);
        }}
        onFocus={() => {
          setOpen(true);
        }}
        onBlur={() => {
          setOpen(false);
        }}
        onKeyDown={onKeyDown}
      />
      {shortcut && !text && <kbd className={styles.shortcut}>{shortcut}</kbd>}
      <ResultList
        listId={listId}
        label={`${label} sonuçları`}
        results={results}
        activeIndex={activeIndex}
        onPick={pick}
        onHover={setActive}
      />
      {open && text.trim() && search.isFetched && search.data?.length === 0 && (
        <p className={styles.none} role="status">
          Eşleşen sembol yok.
        </p>
      )}
    </div>
  );
}

interface ResultListProps {
  listId: string;
  label: string;
  results: Instrument[];
  activeIndex: number;
  onPick: (instrument: Instrument) => void;
  onHover: (index: number) => void;
}

function ResultList({ listId, label, results, activeIndex, onPick, onHover }: ResultListProps) {
  return (
    <ul
      id={listId}
      role="listbox"
      aria-label={label}
      className={styles.results}
      hidden={results.length === 0}
    >
      {results.map((instrument, index) => (
        <li
          key={instrument.id}
          id={`${listId}-${String(index)}`}
          role="option"
          aria-selected={index === activeIndex}
          className={styles.option}
          onMouseDown={(event) => {
            // Keeps focus in the input, so the blur does not close the list before the click lands.
            event.preventDefault();
            onPick(instrument);
          }}
          onMouseMove={() => {
            onHover(index);
          }}
        >
          <span className={styles.symbol}>{instrument.symbol}</span>
          <span className={styles.market}>{instrument.market}</span>
          <span className={styles.name}>{instrument.name}</span>
        </li>
      ))}
    </ul>
  );
}
