import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ApiError } from '../../../api/client';
import { useInstrument } from '../../../catalog/instruments';
import { formatPrice } from '../../../live/format';
import { useFeedSurface } from '../../../live/feedStatus';
import { useNotices } from '../../../notices/noticeStore';
import { cancelOrder, paperKeys, type Order } from '../../../paper/api';
import { formatQuantity } from '../../../paper/money';
import button from '../../../ui/button.module.css';
import styles from '../AccountPanels.module.css';
import { Cell, SymbolCell } from './AccountTable';
import { formatTime, SIDE_LABELS } from './format';

const STATUS_LABELS: Record<Order['status'], string> = {
  open: 'Açık',
  partially_filled: 'Kısmen gerçekleşti',
  filled: 'Gerçekleşti',
  canceled: 'İptal edildi',
  expired: 'Süresi doldu',
  rejected: 'Reddedildi',
};

const REJECT_LABELS: Record<string, string> = {
  insufficient_buying_power: 'bakiye yetersiz',
  insufficient_position: 'satılabilir adet yetersiz',
  invalid_tick_size: 'fiyat adımı geçersiz',
  market_closed: 'piyasa kapalı',
  no_fresh_quote: 'güncel fiyat yok',
  price_beyond_buffer: 'fiyat %5 payı aştı',
};

const isOpen = (order: Order) => order.status === 'open' || order.status === 'partially_filled';

export function OrderRow({ order }: { order: Order }) {
  const market = useInstrument(order.instrumentId).data?.market;
  const feed = useFeedSurface(market);
  const reason = order.rejectCode ? ` (${REJECT_LABELS[order.rejectCode] ?? order.rejectCode})` : '';
  // An open order with no usable price simply waits; the row says why nothing happens.
  const waiting =
    isOpen(order) && market !== undefined && feed.status !== 'live' ? ', fiyat verisi yetersiz' : '';
  return (
    <tr>
      <SymbolCell instrumentId={order.instrumentId} />
      <Cell>{SIDE_LABELS[order.side]}</Cell>
      <Cell>{order.type === 'limit' ? 'Limit' : 'Piyasa'}</Cell>
      <Cell isNumeric>
        {formatQuantity(order.filledQuantity)} / {formatQuantity(order.quantity)}
      </Cell>
      <Cell isNumeric>{order.limitPrice === null ? 'Piyasa' : formatPrice(order.limitPrice)}</Cell>
      <Cell>
        <span data-status={order.status}>
          {STATUS_LABELS[order.status]}
          {reason}
          {waiting}
        </span>
      </Cell>
      <Cell isNumeric>{formatTime(order.createdAt)}</Cell>
      {isOpen(order) && (
        <Cell>
          <CancelButton order={order} />
        </Cell>
      )}
    </tr>
  );
}

function CancelButton({ order }: { order: Order }) {
  const queryClient = useQueryClient();
  const push = useNotices((state) => state.push);
  const symbol = useInstrument(order.instrumentId).data?.symbol ?? 'Emir';
  const [busy, setBusy] = useState(false);
  const cancel = async () => {
    setBusy(true);
    try {
      await cancelOrder(order.id);
    } catch (error) {
      push(
        'warning',
        error instanceof ApiError
          ? (error.problem.title ?? 'Emir iptal edilemedi.')
          : 'Emir iptal edilemedi.',
      );
    } finally {
      setBusy(false);
      void queryClient.invalidateQueries({ queryKey: paperKeys.all });
    }
  };
  return (
    <button
      type="button"
      className={[button.ghost, button.compact, styles.cancel].join(' ')}
      aria-label={`${symbol} emrini iptal et`}
      disabled={busy}
      onClick={() => void cancel()}
    >
      İptal
    </button>
  );
}
