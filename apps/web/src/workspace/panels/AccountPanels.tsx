import { formatPrice } from '../../live/format';
import { useBalances, useFills, useOrders, usePositions } from '../../paper/api';
import { formatMoney, formatQuantity } from '../../paper/money';
import { AccountTable, Cell, SymbolCell, type Column } from './account/AccountTable';
import { formatTime, numeric, SIDE_LABELS } from './account/format';
import { OrderRow } from './account/OrderRow';
import { PositionRow } from './account/PositionRow';
import { PanelFrame, Segmented } from './PanelParts';
import { ORDER_VIEWS } from './settings';
import type { PanelProps } from './types';

const ORDER_COLUMNS: Column[] = [
  { label: 'Sembol' },
  { label: 'Yön' },
  { label: 'Tip' },
  numeric('Gerçekleşen / Adet'),
  numeric('Fiyat'),
  { label: 'Durum' },
  numeric('Zaman'),
];

const ORDER_VIEW_LABELS = { open: 'Açık', history: 'Geçmiş' } as const;

export function OrdersPanel({ panelId, title, params, update }: PanelProps<'orders'>) {
  const open = params.settings.view === 'open';
  const orders = useOrders(open ? 'open' : 'closed');
  const rows = orders.data ?? [];
  return (
    <PanelFrame
      label={title}
      toolbar={
        <Segmented
          legend="Emir görünümü"
          name={`order-view-${panelId}`}
          options={ORDER_VIEWS}
          labels={ORDER_VIEW_LABELS}
          value={params.settings.view}
          onChange={(view) => {
            update({ settings: { view } });
          }}
        />
      }
    >
      <AccountTable
        caption={open ? 'Açık emirler' : 'Emir geçmişi'}
        columns={open ? [...ORDER_COLUMNS, { label: 'İşlem' }] : ORDER_COLUMNS}
        empty={open ? 'Açık emir yok' : 'Emir geçmişi boş'}
        rows={rows.length}
        loading={orders.isPending}
        failed={orders.isError}
      >
        {rows.map((order) => (
          <OrderRow key={order.id} order={order} />
        ))}
      </AccountTable>
    </PanelFrame>
  );
}

export function FillsPanel({ title }: PanelProps<'fills'>) {
  const fills = useFills();
  const rows = fills.data ?? [];
  const columns = [
    { label: 'Sembol' },
    { label: 'Yön' },
    ...['Adet', 'Fiyat', 'Komisyon', 'Zaman'].map(numeric),
  ];
  return (
    <PanelFrame label={title}>
      <AccountTable
        caption={title}
        columns={columns}
        empty="Henüz gerçekleşme yok"
        rows={rows.length}
        loading={fills.isPending}
        failed={fills.isError}
      >
        {rows.map((fill) => (
          <tr key={fill.id}>
            <SymbolCell instrumentId={fill.instrumentId} />
            <Cell>{SIDE_LABELS[fill.side]}</Cell>
            <Cell isNumeric>{formatQuantity(fill.quantity)}</Cell>
            <Cell isNumeric>{formatPrice(fill.price)}</Cell>
            <Cell isNumeric>{formatPrice(fill.commission)}</Cell>
            <Cell isNumeric>{formatTime(fill.occurredAt)}</Cell>
          </tr>
        ))}
      </AccountTable>
    </PanelFrame>
  );
}

export function PositionsPanel({ title }: PanelProps<'positions'>) {
  const positions = usePositions();
  const rows = positions.data ?? [];
  const columns = [
    { label: 'Sembol' },
    ...['Adet', 'Satılabilir', 'Ort. maliyet', 'Son fiyat', 'K/Z'].map(numeric),
  ];
  return (
    <PanelFrame label={title}>
      <AccountTable
        caption={title}
        columns={columns}
        empty="Açık pozisyon yok"
        rows={rows.length}
        loading={positions.isPending}
        failed={positions.isError}
      >
        {rows.map((position) => (
          <PositionRow key={position.instrumentId} position={position} />
        ))}
      </AccountTable>
    </PanelFrame>
  );
}

export function BalancesPanel({ title }: PanelProps<'balances'>) {
  const balances = useBalances();
  const rows = balances.data ?? [];
  const columns = [{ label: 'Para birimi' }, ...['Bakiye', 'Rezerv', 'Kullanılabilir'].map(numeric)];
  return (
    <PanelFrame label={title}>
      <AccountTable
        caption={title}
        columns={columns}
        empty="Bakiye bilgisi yok"
        rows={rows.length}
        loading={balances.isPending}
        failed={balances.isError}
      >
        {rows.map((balance) => (
          <tr key={balance.currency}>
            <th scope="row">{balance.currency}</th>
            <Cell isNumeric>{formatMoney(Number(balance.balance), balance.currency)}</Cell>
            <Cell isNumeric>{formatMoney(Number(balance.reserved), balance.currency)}</Cell>
            <Cell isNumeric>{formatMoney(Number(balance.available), balance.currency)}</Cell>
          </tr>
        ))}
      </AccountTable>
    </PanelFrame>
  );
}
