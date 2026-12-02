import { createDockview, type DockviewApi } from 'dockview-react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createDefaultLayout } from './defaultLayout';
import { planRestore } from './restorePlan';
import { asDockview, panelOrder, type LayoutShape } from './serialized';

let counter = 0;
const sequentialIds = () => `panel-${String(++counter)}`;
const docks: DockviewApi[] = [];

beforeAll(() => {
  // jsdom has no layout engine; Dockview only needs the observer to exist.
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe = vi.fn();
      unobserve = vi.fn();
      disconnect = vi.fn();
    },
  );
});

afterEach(() => {
  docks.splice(0).forEach((dock) => {
    dock.dispose();
  });
});

function mountDock(): DockviewApi {
  const element = document.createElement('div');
  document.body.append(element);
  const dock = createDockview(element, {
    createComponent: () => ({ element: document.createElement('div'), init: () => undefined }),
  });
  docks.push(dock);
  return dock;
}

function withUnknownPanel(): { layout: LayoutShape; strangerId: string } {
  const layout = createDefaultLayout(sequentialIds);
  const chartId = panelOrder(layout).find((id) => layout.panels[id]?.contentComponent === 'chart') ?? '';
  const stranger = layout.panels[chartId];
  if (!stranger) throw new Error('default layout has no chart');
  layout.panels[chartId] = { ...stranger, contentComponent: 'newsTicker', title: 'Haber akışı' };
  return { layout, strangerId: chartId };
}

describe('planRestore', () => {
  it('drops a panel of unknown type, prunes it from the grid and the rest restores into Dockview', () => {
    const { layout, strangerId } = withUnknownPanel();

    const plan = planRestore(1, JSON.parse(JSON.stringify(layout)));

    expect(plan.kind).toBe('layout');
    if (plan.kind !== 'layout') return;
    expect(plan.skipped).toEqual([{ title: 'Haber akışı', reason: 'unknownType' }]);
    expect(Object.keys(plan.layout.panels)).not.toContain(strangerId);
    expect(panelOrder(plan.layout)).not.toContain(strangerId);
    const dock = mountDock();
    expect(() => {
      dock.fromJSON(asDockview(plan.layout));
    }).not.toThrow();
    expect(dock.panels.map((panel) => panel.id).sort()).toEqual(Object.keys(plan.layout.panels).sort());
    expect(dock.panels).toHaveLength(9);
  });

  it('skips panels whose settings no longer validate', () => {
    const layout = createDefaultLayout(sequentialIds);
    const id = panelOrder(layout)[0] ?? '';
    layout.panels[id] = {
      ...layout.panels[id],
      id,
      params: { linkGroup: 'A', settings: { watchlistId: 42 } },
    };

    const plan = planRestore(1, layout);

    expect(plan.skipped).toEqual([{ title: 'Takip listesi', reason: 'invalidSettings' }]);
  });

  it('falls back to the default layout when the schema version or the shape cannot be read', () => {
    expect(planRestore(2, createDefaultLayout())).toMatchObject({ kind: 'default', reason: 'schemaVersion' });
    expect(planRestore(1, { panels: 'none' })).toMatchObject({ kind: 'default', reason: 'unreadable' });
    expect(planRestore(1, null)).toMatchObject({ kind: 'default', reason: 'empty' });
  });

  it('falls back when every saved panel is unusable', () => {
    const layout = createDefaultLayout(sequentialIds);
    for (const id of Object.keys(layout.panels)) {
      const panel = layout.panels[id];
      if (panel) layout.panels[id] = { ...panel, contentComponent: 'retired' };
    }

    expect(planRestore(1, layout)).toMatchObject({ kind: 'default', reason: 'allSkipped' });
  });

  it('the default layout restores cleanly with every panel in reading order', () => {
    const layout = createDefaultLayout(sequentialIds);
    const plan = planRestore(1, layout);

    expect(plan).toMatchObject({ kind: 'layout', skipped: [] });
    const dock = mountDock();
    dock.fromJSON(asDockview(layout));
    expect(dock.panels).toHaveLength(10);
    expect(panelOrder(layout).map((id) => layout.panels[id]?.contentComponent)).toEqual([
      'watchlist',
      'chart',
      'chart',
      'instrumentDetail',
      'orderEntry',
      'orders',
      'orders',
      'fills',
      'positions',
      'balances',
    ]);
  });
});
