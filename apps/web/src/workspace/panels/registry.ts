import type { ComponentType } from 'react';
import { WatchlistPanel } from '../watchlist/WatchlistPanel';
import { BalancesPanel, FillsPanel, OrdersPanel, PositionsPanel } from './AccountPanels';
import { AlertsPanel } from './AlertsPanel';
import { panelCatalog, type PanelMeta } from './catalog';
import { ChartPanel } from './ChartPanel';
import { InstrumentDetailPanel } from './InstrumentDetailPanel';
import { OrderEntryPanel } from './OrderEntryPanel';
import { PANEL_TYPES, settingsSchemas, type PanelType } from './settings';
import type { PanelProps } from './types';

export interface PanelDefinition<T extends PanelType> extends PanelMeta<T> {
  type: T;
  settingsSchema: (typeof settingsSchemas)[T];
  component: ComponentType<PanelProps<T>>;
}

type PanelRegistry = { [T in PanelType]: PanelDefinition<T> };

const components: { [T in PanelType]: ComponentType<PanelProps<T>> } = {
  watchlist: WatchlistPanel,
  chart: ChartPanel,
  orderEntry: OrderEntryPanel,
  instrumentDetail: InstrumentDetailPanel,
  orders: OrdersPanel,
  positions: PositionsPanel,
  balances: BalancesPanel,
  fills: FillsPanel,
  alerts: AlertsPanel,
};

function define<T extends PanelType>(type: T): PanelDefinition<T> {
  return { type, ...panelCatalog[type], settingsSchema: settingsSchemas[type], component: components[type] };
}

export const panelRegistry = Object.fromEntries(
  PANEL_TYPES.map((type) => [type, define(type)]),
) as PanelRegistry;
