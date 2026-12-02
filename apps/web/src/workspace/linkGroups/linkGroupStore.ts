import { create } from 'zustand';
import { z } from 'zod';
import { GROUP_IDS, type GroupId } from '../panels/settings';

export type LinkGroupSelection = Record<GroupId, string | null>;

const CHANNEL_NAME = 'terminal-link-groups';
const STORAGE_PREFIX = 'terminal.linkGroups.';
const EMPTY: LinkGroupSelection = { A: null, B: null, C: null, D: null };

const messageSchema = z.object({
  workspaceId: z.string(),
  group: z.enum(GROUP_IDS),
  instrumentId: z.string().nullable(),
});
type LinkGroupMessage = z.infer<typeof messageSchema>;

const selectionSchema = z.object({
  A: z.string().nullable(),
  B: z.string().nullable(),
  C: z.string().nullable(),
  D: z.string().nullable(),
});

export interface LinkGroupState {
  workspaceId: string | null;
  linkGroups: LinkGroupSelection;
  open: (workspaceId: string) => void;
  select: (group: GroupId, instrumentId: string | null) => void;
  receive: (message: unknown) => void;
}

interface Channel {
  postMessage: (message: LinkGroupMessage) => void;
}

export interface LinkGroupDeps {
  storage: Pick<Storage, 'getItem' | 'setItem'> | null;
  connect: (onMessage: (message: unknown) => void) => Channel | null;
}

// The selection is a per-viewer convenience, so it lives in localStorage rather than in the saved layout:
// two tabs on one workspace stay in step through the channel without ever racing each other's layout saves.
export function createLinkGroupStore({ storage, connect }: LinkGroupDeps) {
  let channel: Channel | null = null;
  const read = (workspaceId: string): LinkGroupSelection => {
    try {
      const parsed = selectionSchema.safeParse(
        JSON.parse(storage?.getItem(STORAGE_PREFIX + workspaceId) ?? 'null'),
      );
      return parsed.success ? parsed.data : EMPTY;
    } catch {
      return EMPTY;
    }
  };
  const write = (workspaceId: string, selection: LinkGroupSelection) => {
    try {
      storage?.setItem(STORAGE_PREFIX + workspaceId, JSON.stringify(selection));
    } catch {
      // Storage can be full or blocked (private mode); the in-memory selection still works.
    }
  };

  return create<LinkGroupState>()((set, get) => ({
    workspaceId: null,
    linkGroups: EMPTY,
    open: (workspaceId) => {
      channel ??= connect((message) => {
        get().receive(message);
      });
      set({ workspaceId, linkGroups: read(workspaceId) });
    },
    select: (group, instrumentId) => {
      const { workspaceId, linkGroups } = get();
      if (workspaceId === null || linkGroups[group] === instrumentId) return;
      const next = { ...linkGroups, [group]: instrumentId };
      set({ linkGroups: next });
      write(workspaceId, next);
      channel?.postMessage({ workspaceId, group, instrumentId });
    },
    receive: (message) => {
      const parsed = messageSchema.safeParse(message);
      const { workspaceId, linkGroups } = get();
      if (!parsed.success || parsed.data.workspaceId !== workspaceId) return;
      set({ linkGroups: { ...linkGroups, [parsed.data.group]: parsed.data.instrumentId } });
    },
  }));
}

function browserStorage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

function browserChannel(onMessage: (message: unknown) => void): Channel | null {
  if (typeof BroadcastChannel === 'undefined') return null;
  const channel = new BroadcastChannel(CHANNEL_NAME);
  channel.onmessage = (event: MessageEvent<unknown>) => {
    onMessage(event.data);
  };
  return channel;
}

export const useLinkGroups = createLinkGroupStore({ storage: browserStorage(), connect: browserChannel });
