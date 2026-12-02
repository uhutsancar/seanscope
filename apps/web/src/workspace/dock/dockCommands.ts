import type { DockviewApi, DockviewGroupPanel } from 'dockview-react';
import { notify } from '../../notices/noticeStore';
import { MAX_PANELS, panelCatalog, titleFor } from '../panels/catalog';
import type { PanelParams, PanelType } from '../panels/settings';
import { createDefaultLayout } from '../layout/defaultLayout';
import { asDockview, type LayoutShape } from '../layout/serialized';

/** New panels open as a tab of the focused group, so adding one never reshuffles the rest of the board. */
export function addPanel(api: DockviewApi, type: PanelType): void {
  const meta = panelCatalog[type];
  const sameType = api.panels.filter((panel) => panel.api.component === type).length;
  if (sameType >= meta.maxInstances || api.panels.length >= MAX_PANELS) {
    notify('info', `${meta.title} için panel sınırına ulaşıldı.`);
    return;
  }
  const params: PanelParams = { linkGroup: meta.linkable ? 'A' : 'none', settings: meta.defaultSettings };
  const group = api.activeGroup;
  api.addPanel({
    id: crypto.randomUUID(),
    component: type,
    title: titleFor(
      type,
      meta.defaultSettings,
      api.panels.map((panel) => panel.title ?? ''),
    ),
    params,
    ...(group && { position: { referenceGroup: group, direction: 'within' as const } }),
  });
}

/** fromJSON can still throw on a structurally odd layout the sanitiser let through; the default never does. */
export function restore(api: DockviewApi, layout: LayoutShape): void {
  try {
    api.fromJSON(asDockview(layout));
  } catch {
    api.clear();
    api.fromJSON(asDockview(createDefaultLayout()));
    notify('warning', 'Kayıtlı yerleşim açılamadı; varsayılan yerleşim yüklendi.');
  }
}

const RESIZE_STEP_PX = 32;
const RESIZE_KEYS: Record<string, { width?: number; height?: number }> = {
  ArrowLeft: { width: -RESIZE_STEP_PX },
  ArrowRight: { width: RESIZE_STEP_PX },
  ArrowUp: { height: -RESIZE_STEP_PX },
  ArrowDown: { height: RESIZE_STEP_PX },
};

/** Alt+Shift+arrows resize the focused group: sash dragging has no keyboard path in Dockview. */
export function resizeFromKeyboard(api: DockviewApi, event: KeyboardEvent): boolean {
  const delta = event.altKey && event.shiftKey ? RESIZE_KEYS[event.key] : undefined;
  const group = api.activeGroup;
  if (!delta || group?.api.location.type !== 'grid') return false;
  group.api.setSize({
    ...(delta.width !== undefined && { width: group.api.width + delta.width }),
    ...(delta.height !== undefined && { height: group.api.height + delta.height }),
  });
  return true;
}

/** Moves the group's active panel into a new split beside its group: the keyboard path for re-arranging. */
export function splitActivePanel(
  api: DockviewApi,
  group: DockviewGroupPanel,
  direction: 'right' | 'below',
): void {
  const panel = group.activePanel;
  if (!panel || group.panels.length < 2) {
    notify('info', 'Bölmek için grupta en az iki panel olmalı; paneli başka bir gruba sürükleyebilirsin.');
    return;
  }
  const target = api.addGroup({ referenceGroup: group, direction });
  panel.api.moveTo({ group: target });
}
