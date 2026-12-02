import type { LinkGroup, PanelParams, PanelType, SettingsOf } from './settings';

export interface PanelPatch<T extends PanelType> {
  linkGroup?: LinkGroup;
  settings?: Partial<SettingsOf<T>>;
}

/** Panels never touch Dockview directly, so the same component renders in the dock and in the compact view. */
export interface PanelProps<T extends PanelType> {
  panelId: string;
  title: string;
  params: PanelParams<T>;
  update: (patch: PanelPatch<T>) => void;
}

export function applyPatch<T extends PanelType>(
  params: PanelParams<T>,
  patch: PanelPatch<T>,
): PanelParams<T> {
  return {
    linkGroup: patch.linkGroup ?? params.linkGroup,
    settings: patch.settings ? { ...params.settings, ...patch.settings } : params.settings,
  };
}
