import { useAlertChannel } from '../alerts/alertChannel';
import { useAccountChannel } from '../paper/accountChannel';
import 'dockview-react/dist/styles/dockview.css';
import '../styles/dockview-theme.css';
import { useEffect } from 'react';
import { useClickToPaint } from '../app/clickToPaint';
import { useMarketConnection } from '../live/feedStatus';
import { navigate, paths } from '../app/router';
import type { Me } from '../auth/session';
import { Notices } from '../notices/Notices';
import { ActiveWorkspace } from '../workspace/ActiveWorkspace';
import { useWorkspace, useWorkspaces, type WorkspaceSummary } from '../workspace/api';
import { TopBar } from './TopBar';
import styles from './TerminalPage.module.css';

// One key per account: on a shared browser the next account neither reads nor overwrites the previous one's choice.
const lastWorkspaceKey = (userId: string) => `terminal.lastWorkspace.${userId}`;
const LEGACY_LAST_WORKSPACE_KEY = 'terminal.lastWorkspace';

function lastWorkspace(userId: string): string | null {
  try {
    return window.localStorage.getItem(lastWorkspaceKey(userId));
  } catch {
    return null;
  }
}

function rememberWorkspace(userId: string, id: string): void {
  try {
    window.localStorage.setItem(lastWorkspaceKey(userId), id);
    window.localStorage.removeItem(LEGACY_LAST_WORKSPACE_KEY);
  } catch {
    // Only a convenience for /dashboard without an id; nothing breaks without it.
  }
}

/** The URL names the workspace; a missing or foreign id falls back to the last one used, then the first. */
function pickWorkspace(
  list: WorkspaceSummary[] | undefined,
  requested: string | null,
  userId: string,
): string | null {
  if (!list || list.length === 0) return null;
  const ids = new Set(list.map((workspace) => workspace.id));
  if (requested && ids.has(requested)) return requested;
  const last = lastWorkspace(userId);
  return last && ids.has(last) ? last : (list[0]?.id ?? null);
}

export function TerminalPage({ me, workspaceId }: { me: Me; workspaceId: string | null }) {
  const workspaces = useWorkspaces();
  const activeId = pickWorkspace(workspaces.data, workspaceId, me.id);
  const workspace = useWorkspace(activeId !== null && activeId === workspaceId ? activeId : null);
  useMarketConnection();
  useAccountChannel();
  useAlertChannel();
  useClickToPaint();

  useEffect(() => {
    if (activeId === null) return;
    rememberWorkspace(me.id, activeId);
    if (activeId !== workspaceId) navigate(paths.dashboard(activeId), { replace: true });
  }, [activeId, workspaceId, me.id]);

  const failed = workspaces.isError || workspace.isError;
  return (
    <div className={styles.shell}>
      <h1 className="visually-hidden">Seanscope çalışma alanı</h1>
      <TopBar me={me} workspaces={workspaces.data ?? []} activeId={activeId} />
      <main id="workspace-main" className={styles.main} aria-busy={!workspace.data && !failed}>
        {workspace.data ? (
          <ActiveWorkspace key={workspace.data.id} workspace={workspace.data} />
        ) : (
          <WorkspaceLoading failed={failed} />
        )}
      </main>
      <Notices />
    </div>
  );
}

const SKELETON_FRAMES = ['watchlist', 'chart', 'side', 'account'] as const;

function WorkspaceLoading({ failed }: { failed: boolean }) {
  return (
    <div className={styles.loading}>
      <div className={styles.frames} aria-hidden="true">
        {SKELETON_FRAMES.map((area) => (
          <div key={area} className={[styles.frame, styles[area]].join(' ')} />
        ))}
      </div>
      <p className={styles.status} role={failed ? 'alert' : 'status'}>
        {failed ? 'Çalışma alanı yüklenemedi. Sayfayı yenileyip tekrar dene.' : 'Çalışma alanı yükleniyor'}
      </p>
    </div>
  );
}
