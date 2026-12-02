import type { MouseEvent } from 'react';
import { navigate, paths } from '../app/router';
import type { Me } from '../auth/session';
import { BrandMark, PRODUCT_NAME } from '../ui/Brand';
import type { WorkspaceSummary } from '../workspace/api';
import { AddPanelMenu } from './AddPanelMenu';
import { GlobalSearch } from './GlobalSearch';
import { ConnectionBadge, SaveIndicator } from './StatusBadges';
import styles from './TopBar.module.css';
import { UserMenu } from './UserMenu';
import { WorkspaceTabs } from './WorkspaceTabs';

interface TopBarProps {
  me: Me;
  workspaces: WorkspaceSummary[];
  activeId: string | null;
}

function goHome(event: MouseEvent<HTMLAnchorElement>) {
  if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  event.preventDefault();
  navigate(paths.home);
}

export function TopBar({ me, workspaces, activeId }: TopBarProps) {
  return (
    <header className={styles.topbar}>
      <a href={paths.home} className={styles.home} aria-label={`${PRODUCT_NAME} ana sayfa`} onClick={goHome}>
        <BrandMark />
      </a>
      <WorkspaceTabs workspaces={workspaces} activeId={activeId} />
      <div className={styles.tools}>
        <GlobalSearch />
        <ConnectionBadge />
        <SaveIndicator />
        <AddPanelMenu />
        <UserMenu me={me} />
      </div>
    </header>
  );
}
