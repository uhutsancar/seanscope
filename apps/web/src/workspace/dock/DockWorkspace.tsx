import { DockviewReact, type DockviewApi, type DockviewReadyEvent } from 'dockview-react';
import { useEffect, useEffectEvent, useRef, useState } from 'react';
import { useTheme } from '../../ui/theme';
import type { LayoutShape } from '../layout/serialized';
import { PANEL_TYPES } from '../panels/settings';
import { bindDock } from './bindDock';
import styles from './Dock.module.css';
import { restore } from './dockCommands';
import { DOCK_MESSAGES, DOCK_THEMES } from './dockOptions';
import { DockPanel, EmptyWorkspace, GroupActions, PanelTab } from './DockParts';
import { POPOUT_URL } from './popout';

// Every panel type renders through the same adapter; the adapter reads the type from the panel itself.
const COMPONENTS = Object.fromEntries(PANEL_TYPES.map((type) => [type, DockPanel]));

interface DockWorkspaceProps {
  layout: LayoutShape;
  onLayoutChange: (layout: LayoutShape) => void;
  onSettled: (layout: LayoutShape) => void;
}

export function DockWorkspace({ layout, onLayoutChange, onSettled }: DockWorkspaceProps) {
  const theme = useTheme();
  const container = useRef<HTMLDivElement>(null);
  const [initialLayout] = useState(layout);
  const [api, setApi] = useState<DockviewApi | null>(null);
  const emitChange = useEffectEvent(onLayoutChange);
  const emitSettled = useEffectEvent(onSettled);

  const onReady = (event: DockviewReadyEvent) => {
    restore(event.api, initialLayout);
    setApi(event.api);
  };

  useEffect(() => {
    if (!api || !container.current) return;
    return bindDock(api, container.current, {
      onLayoutChange: (next) => {
        emitChange(next);
      },
      onSettled: (settled) => {
        emitSettled(settled);
      },
    });
  }, [api]);

  return (
    <DockviewReact
      ref={container}
      className={styles.dock}
      components={COMPONENTS}
      defaultTabComponent={PanelTab}
      rightHeaderActionsComponent={GroupActions}
      watermarkComponent={EmptyWorkspace}
      theme={DOCK_THEMES[theme]}
      onReady={onReady}
      popoutUrl={POPOUT_URL}
      disableFloatingGroups
      messages={DOCK_MESSAGES}
    />
  );
}
