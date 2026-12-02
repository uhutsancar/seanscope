import { create } from 'zustand';
import type { SaverSnapshot } from './layout/layoutSaver';
import type { LinkGroup, PanelType } from './panels/settings';

export type PanelCounts = Partial<Record<PanelType, number>>;

/** Offered by the mounted view; the compact view offers none, so "Modül ekle" is disabled there. */
interface ViewCommands {
  addPanel: (type: PanelType) => void;
}

interface WorkspaceCommands {
  rename: (name: string) => void;
  resetLayout: () => void;
  retrySave: () => void;
}

/** UI state shared between the top bar and whichever workspace view (dock or compact) is mounted. */
interface WorkspaceSessionState {
  save: SaverSnapshot;
  panelCounts: PanelCounts;
  activeLinkGroup: LinkGroup;
  viewCommands: ViewCommands | null;
  workspaceCommands: WorkspaceCommands | null;
}

export const useWorkspaceSession = create<WorkspaceSessionState>()(() => ({
  save: { status: 'idle', conflict: null },
  panelCounts: {},
  activeLinkGroup: 'A',
  viewCommands: null,
  workspaceCommands: null,
}));

export const updateSession = (patch: Partial<WorkspaceSessionState>) => {
  useWorkspaceSession.setState(patch);
};
