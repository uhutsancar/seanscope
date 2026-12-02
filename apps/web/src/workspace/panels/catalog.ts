import type { IconName } from '../../ui/Icon';
import type { PanelType, SettingsOf } from './settings';

export interface PanelMeta<T extends PanelType> {
  title: string;
  icon: IconName;
  defaultSettings: SettingsOf<T>;
  /** Sums to the 20-panel workspace limit, so the add menu can never build a layout the server refuses. */
  maxInstances: number;
  /** Only panels that show an instrument take part in link groups. */
  linkable: boolean;
}

export const MAX_PANELS = 20;

export const panelCatalog: { [T in PanelType]: PanelMeta<T> } = {
  watchlist: {
    title: 'Takip listesi',
    icon: 'list',
    defaultSettings: { watchlistId: null },
    maxInstances: 4,
    linkable: true,
  },
  chart: {
    title: 'Grafik',
    icon: 'chart',
    defaultSettings: { instrumentId: null, interval: '15m', chartType: 'candles' },
    maxInstances: 6,
    linkable: true,
  },
  orderEntry: {
    title: 'Emir formu',
    icon: 'ticket',
    defaultSettings: { instrumentId: null },
    maxInstances: 2,
    linkable: true,
  },
  instrumentDetail: {
    title: 'Varlık detayı',
    icon: 'info',
    defaultSettings: { instrumentId: null },
    maxInstances: 2,
    linkable: true,
  },
  orders: {
    title: 'Emirler',
    icon: 'orders',
    defaultSettings: { view: 'open' },
    maxInstances: 2,
    linkable: false,
  },
  positions: {
    title: 'Pozisyonlar',
    icon: 'positions',
    defaultSettings: {},
    maxInstances: 1,
    linkable: false,
  },
  balances: { title: 'Bakiye', icon: 'balance', defaultSettings: {}, maxInstances: 1, linkable: false },
  fills: { title: 'Gerçekleşmeler', icon: 'fills', defaultSettings: {}, maxInstances: 1, linkable: false },
  alerts: { title: 'Alarmlar', icon: 'bell', defaultSettings: {}, maxInstances: 1, linkable: false },
};

const ORDER_VIEW_TITLES = { open: 'Açık emirler', history: 'Emir geçmişi' } as const;

/** Tab titles stay fixed once created; a number tells same-titled panels apart for screen readers. */
export function titleFor<T extends PanelType>(
  type: T,
  settings: SettingsOf<T>,
  existingTitles: readonly string[],
): string {
  const base =
    type === 'orders' ? ORDER_VIEW_TITLES[(settings as SettingsOf<'orders'>).view] : panelCatalog[type].title;
  if (!existingTitles.includes(base)) return base;
  let suffix = 2;
  while (existingTitles.includes(`${base} ${String(suffix)}`)) suffix++;
  return `${base} ${String(suffix)}`;
}
