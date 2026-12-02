import { useVirtualizer, type Virtualizer } from '@tanstack/react-virtual';
import { useRef, useState, type KeyboardEvent } from 'react';
import type { Instrument } from '../../catalog/instruments';
import { cx } from '../../ui/cx';
import { COARSE_POINTER_QUERY, useMediaQuery } from '../../ui/useMediaQuery';
import styles from './Watchlist.module.css';
import { WatchlistRow, type DragState } from './WatchlistRow';

const ROW_PX = 32;
const COARSE_ROW_PX = 44;
const OVERSCAN = 8;
const PAGE_ROWS = 10;
const COLUMNS = ['Sembol', 'Piyasa', 'Son', 'Değ. %', 'Durum'];

interface WatchlistTableProps {
  listId: string;
  listName: string;
  items: Instrument[];
  selectedId: string | null;
  onChoose: (instrument: Instrument) => void;
  onRemove: (instrument: Instrument) => void;
  onMove: (from: number, to: number) => void;
}

function targetRow(key: string, index: number, count: number): number | undefined {
  const target = {
    ArrowDown: index + 1,
    ArrowUp: index - 1,
    Home: 0,
    End: count - 1,
    PageDown: index + PAGE_ROWS,
    PageUp: index - PAGE_ROWS,
  }[key];
  return target === undefined ? undefined : Math.max(0, Math.min(target, count - 1));
}

export function WatchlistTable({
  listId,
  listName,
  items,
  selectedId,
  onChoose,
  onRemove,
  onMove,
}: WatchlistTableProps) {
  const scroller = useRef<HTMLDivElement>(null);
  const rowHeight = useMediaQuery(COARSE_POINTER_QUERY) ? COARSE_ROW_PX : ROW_PX;
  const virtualizer = useVirtualizer({
    count: items.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: OVERSCAN,
  });
  const [active, setActive] = useState(0);
  const activeIndex = Math.max(0, Math.min(active, items.length - 1));
  const rowId = (index: number) => `${listId}-row-${String(index)}`;

  const focusRow = (index: number) => {
    setActive(index);
    virtualizer.scrollToIndex(index);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const current = items[activeIndex];
    if (!current) return;
    const step = { ArrowUp: -1, ArrowDown: 1 }[event.key];
    if (event.altKey && step !== undefined) {
      event.preventDefault();
      const to = activeIndex + step;
      if (to >= 0 && to < items.length) {
        onMove(activeIndex, to);
        focusRow(to);
      }
      return;
    }
    const target = targetRow(event.key, activeIndex, items.length);
    if (target !== undefined) focusRow(target);
    else if (event.key === 'Enter') onChoose(current);
    else if (event.key === 'Delete' || event.key === 'Backspace') onRemove(current);
    else return;
    event.preventDefault();
  };

  return (
    <>
      <p id={`${listId}-keys`} className="visually-hidden">
        Ok tuşlarıyla gez, Enter ile sembolü gruba gönder, Delete ile çıkar, Alt ve ok tuşlarıyla taşı.
      </p>
      <div
        role="grid"
        aria-label={`${listName} listesi`}
        aria-rowcount={items.length + 1}
        aria-colcount={COLUMNS.length}
        aria-activedescendant={items.length > 0 ? rowId(activeIndex) : undefined}
        aria-describedby={`${listId}-keys`}
        tabIndex={0}
        className={styles.grid}
        onKeyDown={onKeyDown}
      >
        <div role="row" aria-rowindex={1} className={cx(styles.row, styles.headerRow)}>
          {COLUMNS.map((column) => (
            <span key={column} role="columnheader">
              {column}
            </span>
          ))}
        </div>
        <div ref={scroller} role="rowgroup" className={styles.scroller}>
          <RowList
            items={items}
            virtualizer={virtualizer}
            activeIndex={activeIndex}
            selectedId={selectedId}
            rowId={rowId}
            onPress={(index) => {
              focusRow(index);
              const instrument = items[index];
              if (instrument) onChoose(instrument);
            }}
            onMove={onMove}
          />
        </div>
      </div>
    </>
  );
}

interface RowListProps {
  items: Instrument[];
  virtualizer: Virtualizer<HTMLDivElement, Element>;
  activeIndex: number;
  selectedId: string | null;
  rowId: (index: number) => string;
  onPress: (index: number) => void;
  onMove: (from: number, to: number) => void;
}

function RowList({ items, virtualizer, activeIndex, selectedId, rowId, onPress, onMove }: RowListProps) {
  const [drag, setDrag] = useState<DragState | null>(null);
  return (
    <div className={styles.track} style={{ height: virtualizer.getTotalSize() }}>
      {virtualizer.getVirtualItems().map((row) => {
        const instrument = items[row.index];
        return (
          instrument && (
            <WatchlistRow
              key={instrument.id}
              id={rowId(row.index)}
              instrument={instrument}
              index={row.index}
              start={row.start}
              size={row.size}
              active={row.index === activeIndex}
              selected={instrument.id === selectedId}
              drag={drag}
              setDrag={setDrag}
              onPress={onPress}
              onMove={onMove}
            />
          )
        );
      })}
    </div>
  );
}
