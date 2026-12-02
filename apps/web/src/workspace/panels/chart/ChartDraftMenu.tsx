import { useLayoutEffect, useRef } from 'react';
import { useNotices } from '../../../notices/noticeStore';
import { useTickRules, type OrderSide } from '../../../paper/api';
import { useDraftStore } from '../../../paper/draftStore';
import { nearestTick, priceText, tickFor } from '../../../paper/money';
import styles from '../../../ui/Menu.module.css';

export interface DraftPoint {
  x: number;
  y: number;
  price: number;
}

interface ChartDraftMenuProps {
  instrumentId: string;
  market: string;
  point: DraftPoint;
  onAlert: (price: number) => void;
  onClose: () => void;
}

const EDGE_PX = 8;
const SIDES: [OrderSide, string][] = [
  ['buy', 'alış'],
  ['sell', 'satış'],
];

/**
 * Right-click (or Alt+B / Alt+S) on the chart: "a limit draft at this price". It only fills the order ticket that
 * shows this symbol; the order itself still needs the ticket's confirmation.
 */
export function ChartDraftMenu({ instrumentId, market, point, onAlert, onClose }: ChartDraftMenuProps) {
  const popover = useRef<HTMLDivElement>(null);
  const rules = useTickRules().data;
  const push = useNotices((state) => state.push);
  const price = rules ? nearestTick(rules, market, point.price) : null;
  const label = price === null || !rules ? '…' : priceText(price, tickFor(rules, market, price));

  useLayoutEffect(() => {
    const element = popover.current;
    if (!element) return;
    element.showPopover();
    const view = element.ownerDocument.defaultView ?? window;
    element.style.left = `${String(Math.max(EDGE_PX, Math.min(point.x, view.innerWidth - element.offsetWidth - EDGE_PX)))}px`;
    element.style.top = `${String(Math.max(EDGE_PX, Math.min(point.y, view.innerHeight - element.offsetHeight - EDGE_PX)))}px`;
    element.querySelector<HTMLButtonElement>('[role="menuitem"]')?.focus();
  }, [point]);

  const choose = (side: OrderSide) => {
    popover.current?.hidePopover();
    if (price === null) return;
    const sent = useDraftStore.getState().send({ instrumentId, side, price, pickedPrice: point.price });
    push(
      sent ? 'info' : 'warning',
      sent
        ? 'Taslak emir formuna aktarıldı; onaylamadan emir gönderilmez.'
        : 'Bu sembolü gösteren bir emir formu yok. Emir formunu grafikle aynı bağlantı grubuna al.',
    );
  };

  return (
    <div
      ref={popover}
      popover="auto"
      role="menu"
      aria-label="Grafikten emir taslağı"
      className={styles.menu}
      onToggle={(event) => {
        if (event.newState === 'closed') onClose();
      }}
    >
      {SIDES.map(([side, text]) => (
        <button
          key={side}
          type="button"
          role="menuitem"
          className={styles.item}
          disabled={price === null}
          onClick={() => {
            choose(side);
          }}
        >
          <span className={styles.label}>Bu fiyattan limit {text} taslağı</span>
          <span className={styles.hint}>{label}</span>
        </button>
      ))}
      <button
        type="button"
        role="menuitem"
        className={styles.item}
        disabled={price === null}
        onClick={() => {
          popover.current?.hidePopover();
          if (price !== null) onAlert(price);
        }}
      >
        <span className={styles.label}>Bu fiyata alarm kur</span>
        <span className={styles.hint}>{label}</span>
      </button>
    </div>
  );
}
