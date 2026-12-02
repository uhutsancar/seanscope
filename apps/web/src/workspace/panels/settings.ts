import { z } from 'zod';

// Mirrors the server's PanelCatalog (src/Terminal.Modules.Workspace/PanelCatalog.cs). Keep both in step.
export const PANEL_TYPES = [
  'watchlist',
  'chart',
  'orderEntry',
  'instrumentDetail',
  'orders',
  'positions',
  'balances',
  'fills',
  'alerts',
] as const;
export type PanelType = (typeof PANEL_TYPES)[number];

export const GROUP_IDS = ['A', 'B', 'C', 'D'] as const;
export type GroupId = (typeof GROUP_IDS)[number];
export const LINK_GROUPS = ['none', ...GROUP_IDS] as const;
export type LinkGroup = (typeof LINK_GROUPS)[number];

export const INTERVALS = ['1m', '5m', '15m', '1h', '1d'] as const;
export const CHART_TYPES = ['candles', 'hollow', 'bars', 'line', 'area'] as const;
export const ORDER_VIEWS = ['open', 'history'] as const;

const instrumentId = z.guid().nullable();

export const settingsSchemas = {
  watchlist: z.strictObject({ watchlistId: z.guid().nullable() }),
  chart: z.strictObject({ instrumentId, interval: z.enum(INTERVALS), chartType: z.enum(CHART_TYPES) }),
  orderEntry: z.strictObject({ instrumentId }),
  instrumentDetail: z.strictObject({ instrumentId }),
  orders: z.strictObject({ view: z.enum(ORDER_VIEWS) }),
  positions: z.strictObject({}),
  balances: z.strictObject({}),
  fills: z.strictObject({}),
  alerts: z.strictObject({}),
} satisfies Record<PanelType, z.ZodType>;

export type SettingsOf<T extends PanelType> = z.infer<(typeof settingsSchemas)[T]>;

export const linkGroupSchema = z.enum(LINK_GROUPS);

/** What every panel instance carries in Dockview's `params`, and therefore in the saved layout. */
export interface PanelParams<T extends PanelType = PanelType> {
  linkGroup: LinkGroup;
  settings: SettingsOf<T>;
}

export function parsePanelParams<T extends PanelType>(type: T, params: unknown): PanelParams<T> | null {
  const parsed = z.object({ linkGroup: linkGroupSchema, settings: settingsSchemas[type] }).safeParse(params);
  return parsed.success ? (parsed.data as PanelParams<T>) : null;
}

export const isPanelType = (value: unknown): value is PanelType =>
  typeof value === 'string' && (PANEL_TYPES as readonly string[]).includes(value);
