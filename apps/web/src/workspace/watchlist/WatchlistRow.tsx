import type { DragEvent } from 'react';
import type { Instrument } from '../../catalog/instruments';
import { Icon } from '../../ui/Icon';
import { MarketBadge } from '../panels/PanelParts';
import { LiveQuoteCells } from './LiveQuoteCells';
import styles from './Watchlist.module.css';

export interface DragState {
  from: number;
  over: number;
}

const DRAG_TYPE = 'application/x-terminal-watchlist-row';

interface WatchlistRowProps {
  id: string;
  instrument: Instrument;
  index: number;
  start: number;
  size: number;
  active: boolean;
  selected: boolean;
  drag: DragState | null;
  setDrag: (drag: DragState | null) => void;
  onPress: (index: number) => void;
  onMove: (from: number, to: number) => void;
}

function dropSide(drag: DragState | null, index: number): 'before' | 'after' | undefined {
  if (drag?.over !== index || drag.from === index) return undefined;
  return drag.from < index ? 'after' : 'before';
}

export function WatchlistRow(props: WatchlistRowProps) {
  const { id, instrument, index, start, size, active, selected, drag, setDrag, onPress, onMove } = props;
  const onDragOver = (event: DragEvent) => {
    if (!drag) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = 'move';
    if (drag.over !== index) setDrag({ ...drag, over: index });
  };

  return (
    <div
      id={id}
      role="row"
      // Named by symbol and market only: the cells' own text runs together and changes on every tick.
      aria-label={`${instrument.symbol} ${instrument.market}`}
      aria-rowindex={index + 2}
      aria-selected={selected}
      data-active={active || undefined}
      data-drop={dropSide(drag, index)}
      className={styles.row}
      style={{ height: size, transform: `translateY(${String(start)}px)` }}
      draggable
      onClick={() => {
        onPress(index);
      }}
      onDragStart={(event) => {
        event.dataTransfer.effectAllowed = 'move';
        event.dataTransfer.setData(DRAG_TYPE, instrument.id);
        setDrag({ from: index, over: index });
      }}
      onDragOver={onDragOver}
      onDrop={(event) => {
        event.preventDefault();
        if (drag) onMove(drag.from, drag.over);
        setDrag(null);
      }}
      onDragEnd={() => {
        setDrag(null);
      }}
    >
      <span role="gridcell" className={styles.symbolCell} title={instrument.name}>
        <Icon name="grip" className={styles.grip} />
        <span className={styles.symbol}>{instrument.symbol}</span>
      </span>
      <span role="gridcell">
        <MarketBadge market={instrument.market} />
      </span>
      <LiveQuoteCells instrumentId={instrument.id} market={instrument.market} />
    </div>
  );
}
