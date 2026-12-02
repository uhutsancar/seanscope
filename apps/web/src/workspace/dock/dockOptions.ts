import type { DockviewMessages, DockviewTheme, Position } from 'dockview-react';

const GROUP_GAP_PX = 6;

const base = {
  gap: GROUP_GAP_PX,
  dndOverlayMounting: 'absolute',
  dndPanelOverlay: 'group',
  dndTabIndicator: 'line',
} satisfies Partial<DockviewTheme>;

// The class must start with "dockview-theme-": Dockview copies only that class onto popout windows.
export const DOCK_THEMES = {
  dark: { ...base, name: 'terminal', className: 'dockview-theme-terminal', colorScheme: 'dark' },
  light: {
    ...base,
    name: 'terminal-light',
    className: 'dockview-theme-terminal-light',
    colorScheme: 'light',
  },
} satisfies Record<string, DockviewTheme>;

const POSITIONS: Record<Position, string> = {
  top: 'üstüne',
  bottom: 'altına',
  left: 'soluna',
  right: 'sağına',
  center: 'sekme olarak içine',
};

export const DOCK_MESSAGES: DockviewMessages = {
  panelOpened: (title) => `${title} açıldı`,
  panelClosed: (title) => `${title} kapatıldı`,
  groupMaximized: (title) => `${title} büyütüldü`,
  groupRestored: (title) => `${title} eski boyutuna döndü`,
  groupFloated: (title) => `${title} yüzer pencereye alındı`,
  groupDocked: (title) => `${title} yerleşime geri alındı`,
  groupPoppedOut: (title) => `${title} ayrı pencereye alındı`,
  closeTab: (title) => `${title} panelini kapat`,
  closeTabPlain: () => 'Paneli kapat',
  movePickTarget: (source, target, current, total) =>
    `${source} taşınıyor. Hedef ${target} (${String(current)}/${String(total)}). Ok tuşlarıyla seç, Enter ile onayla, Escape ile vazgeç.`,
  movePickEdge: (position, target) => `${target} grubunun ${POSITIONS[position]}. Enter ile bırak.`,
  moveCommitted: (source, target, position) =>
    `${source}, ${target} grubunun ${POSITIONS[position]} taşındı.`,
  moveCancelled: () => 'Taşıma iptal edildi.',
  moveNotAllowed: () => 'Bu konuma taşınamaz.',
  moveFloated: (source) => `${source} yüzer pencereye alındı.`,
};
