import { describe, expect, it } from 'vitest';
import { MAX_PANELS } from './catalog';
import { panelRegistry } from './registry';
import { PANEL_TYPES, parsePanelParams } from './settings';

const ID = '0199b6a1-7c3e-7000-8000-000000000001';

describe('panelRegistry', () => {
  it('describes every panel type with the fields the catalogue promises', () => {
    for (const type of PANEL_TYPES) {
      const definition = panelRegistry[type];
      expect(definition.type).toBe(type);
      expect(definition.title).not.toBe('');
      expect(definition.icon).toBeTruthy();
      expect(definition.component).toBeTypeOf('function');
      expect(definition.maxInstances).toBeGreaterThan(0);
      expect(definition.settingsSchema.safeParse(definition.defaultSettings).success).toBe(true);
    }
  });

  it('never lets the add menu build more panels than the server accepts', () => {
    const total = PANEL_TYPES.reduce((sum, type) => sum + panelRegistry[type].maxInstances, 0);
    expect(total).toBeLessThanOrEqual(MAX_PANELS);
  });

  it.each([
    ['chart', { instrumentId: null, interval: '5m', chartType: 'candles' }],
    ['chart', { instrumentId: ID, interval: '1d', chartType: 'line' }],
    ['watchlist', { watchlistId: ID }],
    ['orders', { view: 'history' }],
    ['positions', {}],
  ] as const)('accepts valid %s settings', (type, settings) => {
    expect(parsePanelParams(type, { linkGroup: 'A', settings })).toEqual({ linkGroup: 'A', settings });
  });

  it.each([
    {
      reason: 'unknown interval',
      type: 'chart',
      settings: { instrumentId: null, interval: '7m', chartType: 'candles' },
    },
    { reason: 'missing chart type', type: 'chart', settings: { instrumentId: null, interval: '5m' } },
    {
      reason: 'a code for an id',
      type: 'chart',
      settings: { instrumentId: 'AAPL', interval: '5m', chartType: 'line' },
    },
    {
      reason: 'an extra field',
      type: 'chart',
      settings: { instrumentId: null, interval: '5m', chartType: 'line', x: 1 },
    },
    { reason: 'an unknown order view', type: 'orders', settings: { view: 'all' } },
    { reason: 'settings on a settings-free panel', type: 'positions', settings: { filter: 'open' } },
  ] as const)('rejects $type settings with $reason', ({ type, settings }) => {
    expect(parsePanelParams(type, { linkGroup: 'none', settings })).toBeNull();
  });

  it('rejects a link group outside none and A–D', () => {
    expect(parsePanelParams('positions', { linkGroup: 'E', settings: {} })).toBeNull();
    expect(parsePanelParams('positions', { settings: {} })).toBeNull();
  });
});
