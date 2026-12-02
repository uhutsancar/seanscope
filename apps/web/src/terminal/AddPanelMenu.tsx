import { Icon } from '../ui/Icon';
import { Menu, type MenuItem } from '../ui/Menu';
import { MAX_PANELS, panelCatalog } from '../workspace/panels/catalog';
import { PANEL_TYPES } from '../workspace/panels/settings';
import { useWorkspaceSession } from '../workspace/session';
import styles from './TopBar.module.css';

export function AddPanelMenu() {
  const counts = useWorkspaceSession((state) => state.panelCounts);
  const addPanel = useWorkspaceSession((state) => state.viewCommands?.addPanel);
  const total = Object.values(counts).reduce((sum, count) => sum + count, 0);

  const items: MenuItem[] = PANEL_TYPES.map((type) => {
    const meta = panelCatalog[type];
    const full = (counts[type] ?? 0) >= meta.maxInstances || total >= MAX_PANELS;
    return {
      label: meta.title,
      icon: meta.icon,
      disabled: !addPanel || full,
      hint: !addPanel ? 'Geniş ekranda' : full ? `En fazla ${String(meta.maxInstances)}` : undefined,
      onSelect: () => {
        addPanel?.(type);
      },
    };
  });

  return (
    <Menu label="Modül ekle" items={items} align="end" triggerClassName={styles.addPanel}>
      <Icon name="plus" />
      <span className={styles.addPanelLabel}>Modül ekle</span>
    </Menu>
  );
}
