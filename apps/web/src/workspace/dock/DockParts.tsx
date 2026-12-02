import type {
  IDockviewHeaderActionsProps,
  IDockviewPanelHeaderProps,
  IDockviewPanelProps,
} from 'dockview-react';
import { useSyncExternalStore } from 'react';
import { Icon } from '../../ui/Icon';
import { Menu, type MenuItem } from '../../ui/Menu';
import { LinkGroupBadge } from '../linkGroups/LinkGroupPicker';
import { panelCatalog } from '../panels/catalog';
import { PanelHost } from '../panels/PanelHost';
import { isPanelType, linkGroupSchema } from '../panels/settings';
import { useWorkspaceSession } from '../session';
import styles from './Dock.module.css';
import { splitActivePanel } from './dockCommands';
import { openPopout } from './popout';

type Params = Record<string, unknown>;

export function DockPanel({ api, params }: IDockviewPanelProps<Params>) {
  return (
    <PanelHost
      type={api.component}
      panelId={api.id}
      title={api.title ?? ''}
      rawParams={params}
      onParams={(next) => {
        api.updateParameters(next);
      }}
    />
  );
}

export function PanelTab({ api, params }: IDockviewPanelHeaderProps<Params>) {
  const type = api.component;
  const meta = isPanelType(type) ? panelCatalog[type] : null;
  const linkGroup = linkGroupSchema.safeParse(params.linkGroup).data ?? 'none';
  const title = api.title ?? '';
  return (
    <span className={styles.tab}>
      {meta && <Icon name={meta.icon} className={styles.tabIcon} />}
      {/* A real button, so keyboard users can reach and open every tab; Dockview's tab itself is not focusable. */}
      <button
        type="button"
        className={styles.tabTitle}
        onClick={() => {
          api.setActive();
        }}
      >
        {title}
      </button>
      {meta?.linkable && linkGroup !== 'none' && <LinkGroupBadge group={linkGroup} />}
      <button
        type="button"
        className={styles.tabClose}
        aria-label={`${title} panelini kapat`}
        title="Paneli kapat"
        onPointerDown={(event) => {
          event.stopPropagation();
        }}
        onClick={(event) => {
          event.stopPropagation();
          api.close();
        }}
      >
        <Icon name="close" />
      </button>
    </span>
  );
}

function useGroupLocation(group: IDockviewHeaderActionsProps['group']) {
  return useSyncExternalStore(
    (listener) => {
      const subscription = group.api.onDidLocationChange(listener);
      return () => {
        subscription.dispose();
      };
    },
    () => group.api.location.type,
  );
}

export function GroupActions({ group, containerApi }: IDockviewHeaderActionsProps) {
  const location = useGroupLocation(group);
  const inPopout = location === 'popout';
  const menu: MenuItem[] = [
    {
      label: 'Sağa ayır',
      icon: 'popout',
      onSelect: () => {
        splitActivePanel(containerApi, group, 'right');
      },
    },
    {
      label: 'Alta ayır',
      icon: 'arrowDown',
      onSelect: () => {
        splitActivePanel(containerApi, group, 'below');
      },
    },
    {
      label: group.api.isMaximized() ? 'Eski boyutuna döndür' : 'Büyüt',
      icon: 'maximize',
      disabled: inPopout,
      onSelect: () => {
        if (group.api.isMaximized()) group.api.exitMaximized();
        else group.api.maximize();
      },
    },
    { label: 'Paneli kapat', icon: 'close', onSelect: () => group.activePanel?.api.close() },
  ];
  return (
    <div className={styles.groupActions}>
      <button
        type="button"
        className={styles.groupAction}
        aria-label={inPopout ? 'Ana pencereye geri al' : 'Ayrı pencereye al'}
        title={inPopout ? 'Ana pencereye geri al' : 'Ayrı pencereye al'}
        onClick={() => {
          if (group.api.location.type === 'popout') group.api.location.getWindow().close();
          else void openPopout(containerApi, group);
        }}
      >
        <Icon name={inPopout ? 'popin' : 'popout'} />
      </button>
      <Menu
        label="Panel işlemleri (Alt+Shift+oklar boyutlandırır)"
        items={menu}
        align="end"
        triggerClassName={styles.groupAction}
      >
        <Icon name="more" />
      </Menu>
    </div>
  );
}

export function EmptyWorkspace() {
  const addPanel = useWorkspaceSession((state) => state.viewCommands?.addPanel);
  return (
    <div className={styles.watermark}>
      <p className={styles.watermarkTitle}>Çalışma alanı boş</p>
      <p>Üst çubuktaki Modül ekle menüsünden panel ekle.</p>
      {addPanel && (
        <button
          type="button"
          className={styles.watermarkAction}
          onClick={() => {
            addPanel('watchlist');
          }}
        >
          <Icon name="plus" />
          Takip listesi ekle
        </button>
      )}
    </div>
  );
}
