import { MAX_PANELS, panelCatalog } from '../panels/catalog';
import { isPanelType, parsePanelParams, type PanelType } from '../panels/settings';
import {
  LAYOUT_SCHEMA_VERSION,
  layoutShapeSchema,
  panelOrder,
  type GridNode,
  type LayoutShape,
} from './serialized';

export interface SkippedPanel {
  title: string;
  reason: 'unknownType' | 'invalidSettings' | 'limit';
}

export type RestorePlan =
  | { kind: 'layout'; layout: LayoutShape; skipped: SkippedPanel[] }
  | {
      kind: 'default';
      reason: 'empty' | 'schemaVersion' | 'unreadable' | 'allSkipped';
      skipped: SkippedPanel[];
    };

/**
 * Decides what to hand Dockview's fromJSON: the saved layout minus every panel this build cannot render,
 * or the default layout when nothing usable is left. A bad panel never takes the whole workspace down.
 */
export function planRestore(schemaVersion: number, raw: unknown): RestorePlan {
  if (raw === null || raw === undefined) return { kind: 'default', reason: 'empty', skipped: [] };
  if (schemaVersion !== LAYOUT_SCHEMA_VERSION)
    return { kind: 'default', reason: 'schemaVersion', skipped: [] };
  const shape = layoutShapeSchema.safeParse(raw);
  if (!shape.success) return { kind: 'default', reason: 'unreadable', skipped: [] };

  const { keep, panels, skipped } = selectPanels(shape.data);
  if (keep.size === 0 && skipped.length > 0) return { kind: 'default', reason: 'allSkipped', skipped };

  const root = pruneNode(shape.data.grid.root, keep) ?? {
    type: 'branch',
    data: [],
    size: shape.data.grid.root.size,
  };
  const { activeGroup } = shape.data;
  const layout: LayoutShape = {
    ...shape.data,
    grid: { ...shape.data.grid, root },
    panels,
    popoutGroups: prunePopouts(shape.data.popoutGroups ?? [], keep),
    // Floating groups are switched off in this app; a layout carrying them came from elsewhere.
    floatingGroups: undefined,
    activeGroup: activeGroup !== undefined && groupExists(root, activeGroup) ? activeGroup : undefined,
  };
  return { kind: 'layout', layout, skipped };
}

function selectPanels(shape: LayoutShape) {
  const keep = new Set<string>();
  const panels: LayoutShape['panels'] = {};
  const skipped: SkippedPanel[] = [];
  const perType = new Map<PanelType, number>();
  for (const id of panelOrder(shape)) {
    const state = shape.panels[id];
    if (!state || keep.has(id)) continue;
    const title = state.title ?? id;
    const type = state.contentComponent;
    if (!isPanelType(type)) {
      skipped.push({ title, reason: 'unknownType' });
      continue;
    }
    const params = parsePanelParams(type, state.params);
    if (!params) {
      skipped.push({ title, reason: 'invalidSettings' });
      continue;
    }
    const count = perType.get(type) ?? 0;
    if (count >= panelCatalog[type].maxInstances || keep.size >= MAX_PANELS) {
      skipped.push({ title, reason: 'limit' });
      continue;
    }
    perType.set(type, count + 1);
    keep.add(id);
    panels[id] = { ...state, params };
  }
  return { keep, panels, skipped };
}

type PopoutGroup = NonNullable<LayoutShape['popoutGroups']>[number];

function prunePopouts(popouts: PopoutGroup[], keep: Set<string>): PopoutGroup[] {
  const kept: PopoutGroup[] = [];
  for (const popout of popouts) {
    if (popout.grid) {
      const root = pruneNode(popout.grid.root, keep);
      if (root) kept.push({ ...popout, grid: { ...popout.grid, root } });
      continue;
    }
    const data = popout.data ? pruneLeafData(popout.data, keep) : null;
    if (data) kept.push({ ...popout, data });
  }
  return kept;
}

function pruneLeafData(data: Extract<GridNode, { type: 'leaf' }>['data'], keep: Set<string>) {
  const views = data.views.filter((view) => keep.has(view));
  if (views.length === 0) return null;
  const activeView = data.activeView !== undefined && keep.has(data.activeView) ? data.activeView : views[0];
  return { ...data, views, activeView };
}

function pruneNode(node: GridNode, keep: Set<string>): GridNode | null {
  if (node.type === 'leaf') {
    const data = pruneLeafData(node.data, keep);
    return data ? { ...node, data } : null;
  }
  const children = node.data.map((child) => pruneNode(child, keep)).filter((child) => child !== null);
  return children.length > 0 ? { ...node, data: children } : null;
}

function groupExists(node: GridNode, groupId: string): boolean {
  return node.type === 'leaf'
    ? node.data.id === groupId
    : node.data.some((child) => groupExists(child, groupId));
}
