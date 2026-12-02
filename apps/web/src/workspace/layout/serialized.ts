import type { SerializedDockview } from 'dockview-react';
import { z } from 'zod';
import type { PanelParams } from '../panels/settings';

export const LAYOUT_SCHEMA_VERSION = 1;

export interface LeafData {
  id: string;
  views: string[];
  activeView?: string | undefined;
  [key: string]: unknown;
}

export type GridNode =
  | { type: 'leaf'; data: LeafData; size?: number | undefined; [key: string]: unknown }
  | { type: 'branch'; data: GridNode[]; size?: number | undefined; [key: string]: unknown };

const leafDataSchema = z.looseObject({
  id: z.string(),
  views: z.array(z.string()),
  activeView: z.string().optional(),
});

const gridNodeSchema: z.ZodType<GridNode> = z.lazy(() =>
  z.union([
    z.looseObject({ type: z.literal('leaf'), data: leafDataSchema, size: z.number().optional() }),
    z.looseObject({ type: z.literal('branch'), data: z.array(gridNodeSchema), size: z.number().optional() }),
  ]),
);

const panelStateSchema = z.looseObject({
  id: z.string(),
  contentComponent: z.string().optional(),
  title: z.string().optional(),
  params: z.unknown().optional(),
});

const popoutGroupSchema = z.looseObject({
  data: leafDataSchema.optional(),
  grid: z.looseObject({ root: gridNodeSchema }).optional(),
});

// Only the parts this app walks are checked; Dockview's fromJSON stays the judge of everything else.
export const layoutShapeSchema = z.looseObject({
  grid: z.looseObject({
    root: gridNodeSchema,
    width: z.number(),
    height: z.number(),
    orientation: z.enum(['HORIZONTAL', 'VERTICAL']),
  }),
  panels: z.record(z.string(), panelStateSchema),
  activeGroup: z.string().optional(),
  floatingGroups: z.array(z.unknown()).optional(),
  popoutGroups: z.array(popoutGroupSchema).optional(),
});

export type LayoutShape = z.infer<typeof layoutShapeSchema>;
export type PanelState = LayoutShape['panels'][string];

export const asDockview = (layout: LayoutShape) => layout as unknown as SerializedDockview;

function collectViews(node: GridNode, into: string[]): void {
  if (node.type === 'leaf') into.push(...node.data.views);
  else for (const child of node.data) collectViews(child, into);
}

/** Panel ids in reading order: the main grid depth-first, then popout windows. */
export function panelOrder(layout: LayoutShape): string[] {
  const ids: string[] = [];
  collectViews(layout.grid.root, ids);
  for (const popout of layout.popoutGroups ?? []) {
    if (popout.data) ids.push(...popout.data.views);
    if (popout.grid) collectViews(popout.grid.root, ids);
  }
  return ids.filter((id) => id in layout.panels);
}

export function withPanelParams(layout: LayoutShape, panelId: string, params: PanelParams): LayoutShape {
  const panel = layout.panels[panelId];
  if (!panel) return layout;
  return { ...layout, panels: { ...layout.panels, [panelId]: { ...panel, params } } };
}
