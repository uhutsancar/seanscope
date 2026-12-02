import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { NARROW_QUERY } from '../ui/useMediaQuery';
import styles from './ActiveWorkspace.module.css';
import { saveWorkspace, workspaceKeys, type Workspace, type WorkspaceSummary } from './api';
import { CompactWorkspace } from './compact/CompactWorkspace';
import { ConflictBanner } from './ConflictBanner';
import { DockWorkspace } from './dock/DockWorkspace';
import { createDefaultLayout } from './layout/defaultLayout';
import { LayoutSaver } from './layout/layoutSaver';
import { countPanels, resolveLayout } from './layout/resolveLayout';
import type { LayoutShape } from './layout/serialized';
import { useLinkGroups } from './linkGroups/linkGroupStore';
import { updateSession, useWorkspaceSession } from './session';

interface ViewState {
  narrow: boolean;
  layout: LayoutShape;
  key: number;
}

function syncSummary(queryClient: QueryClient, saved: Workspace) {
  queryClient.setQueryData<WorkspaceSummary[]>(workspaceKeys.list, (list) =>
    list?.map((item) =>
      item.id === saved.id
        ? { ...item, name: saved.name, version: saved.version, updatedAt: saved.updatedAt }
        : item,
    ),
  );
}

/** Owns one open workspace: its save pipeline, which view shows it, and how a version conflict is settled. */
export function ActiveWorkspace({ workspace }: { workspace: Workspace }) {
  const queryClient = useQueryClient();
  const [view, setView] = useState<ViewState>(() => ({
    narrow: window.matchMedia(NARROW_QUERY).matches,
    layout: resolveLayout(workspace.layoutSchemaVersion, workspace.layout),
    key: 0,
  }));
  const latest = useRef(view.layout);
  const [saver] = useState(
    () =>
      new LayoutSaver({
        version: workspace.version,
        send: (change, version, options) => saveWorkspace(workspace.id, change, version, options),
        onSnapshot: (save) => {
          updateSession({ save });
        },
        onSaved: (saved) => {
          syncSummary(queryClient, saved);
        },
      }),
  );
  const conflict = useWorkspaceSession((state) => state.save.conflict);

  const remount = (layout: LayoutShape, narrow = window.matchMedia(NARROW_QUERY).matches) => {
    latest.current = layout;
    setView((current) => ({ narrow, layout, key: current.key + 1 }));
  };
  const remountRef = useRef(remount);
  useEffect(() => {
    remountRef.current = remount;
  });

  useEffect(() => {
    useLinkGroups.getState().open(workspace.id);
    const media = window.matchMedia(NARROW_QUERY);
    const onMedia = () => {
      remountRef.current(latest.current, media.matches);
    };
    const onHide = () => {
      saver.flushNow({ keepalive: true });
    };
    media.addEventListener('change', onMedia);
    window.addEventListener('pagehide', onHide);
    updateSession({
      workspaceCommands: {
        rename: (name) => {
          saver.rename(name);
        },
        resetLayout: () => {
          const fresh = createDefaultLayout();
          saver.scheduleLayout(fresh);
          remountRef.current(fresh);
        },
        retrySave: () => {
          saver.retry();
        },
      },
    });
    return () => {
      media.removeEventListener('change', onMedia);
      window.removeEventListener('pagehide', onHide);
      saver.flushNow({ keepalive: false });
      updateSession({ workspaceCommands: null, save: { status: 'idle', conflict: null } });
    };
  }, [saver, workspace.id]);

  const handlers = {
    onLayoutChange: (layout: LayoutShape) => {
      latest.current = layout;
      updateSession({ panelCounts: countPanels(layout) });
      saver.scheduleLayout(layout);
    },
    onSettled: (layout: LayoutShape) => {
      latest.current = layout;
      updateSession({ panelCounts: countPanels(layout) });
      saver.setBaseline(layout);
    },
  };

  return (
    <div className={styles.workspace}>
      {conflict && (
        <ConflictBanner
          conflict={conflict}
          onLoadServer={() => {
            saver.acceptServer(conflict);
            syncSummary(queryClient, conflict);
            remount(resolveLayout(conflict.layoutSchemaVersion, conflict.layout));
          }}
          onOverwrite={() => {
            saver.overwrite(latest.current);
          }}
        />
      )}
      <div className={styles.view}>
        {view.narrow ? (
          <CompactWorkspace key={view.key} layout={view.layout} {...handlers} />
        ) : (
          <DockWorkspace key={view.key} layout={view.layout} {...handlers} />
        )}
      </div>
    </div>
  );
}
