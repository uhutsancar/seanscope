import { useEffect, useEffectEvent, useState, type KeyboardEvent } from 'react';
import { Icon } from '../../ui/Icon';
import { panelOrder, withPanelParams, type LayoutShape } from '../layout/serialized';
import { panelCatalog } from '../panels/catalog';
import { PanelHost } from '../panels/PanelHost';
import { isPanelType, linkGroupSchema } from '../panels/settings';
import { updateSession } from '../session';
import styles from './CompactWorkspace.module.css';

interface CompactWorkspaceProps {
  layout: LayoutShape;
  onLayoutChange: (layout: LayoutShape) => void;
  onSettled: (layout: LayoutShape) => void;
}

/**
 * One panel at a time with a tab bar, for screens too narrow for a dock. It reads the same saved layout and only
 * ever rewrites panel params, so the desktop arrangement is untouched when the user goes back to a wide screen.
 */
export function CompactWorkspace({ layout: initial, onLayoutChange, onSettled }: CompactWorkspaceProps) {
  const [layout, setLayout] = useState(initial);
  const order = panelOrder(layout);
  const [selected, setSelected] = useState<string | undefined>(order[0]);
  const activeId = selected !== undefined && selected in layout.panels ? selected : order[0];
  const active = activeId === undefined ? undefined : layout.panels[activeId];
  const settle = useEffectEvent(() => {
    onSettled(initial);
  });

  useEffect(() => {
    settle();
    updateSession({ viewCommands: null });
  }, []);

  useEffect(() => {
    const group = linkGroupSchema.safeParse(
      (active?.params as { linkGroup?: unknown } | undefined)?.linkGroup,
    ).data;
    updateSession({ activeLinkGroup: group && group !== 'none' ? group : 'A' });
  }, [active]);

  const onTabKey = (event: KeyboardEvent<HTMLDivElement>) => {
    const index = activeId === undefined ? -1 : order.indexOf(activeId);
    const next = { ArrowRight: index + 1, ArrowLeft: index - 1, Home: 0, End: order.length - 1 }[event.key];
    if (next === undefined || order.length === 0) return;
    event.preventDefault();
    const id = order[(next + order.length) % order.length];
    setSelected(id);
    if (id) document.getElementById(`compact-tab-${id}`)?.focus();
  };

  return (
    <div className={styles.compact}>
      <div
        className={styles.stage}
        role="tabpanel"
        id="compact-stage"
        aria-labelledby={activeId && `compact-tab-${activeId}`}
      >
        {active && activeId && (
          <PanelHost
            key={activeId}
            type={active.contentComponent}
            panelId={activeId}
            title={active.title ?? ''}
            rawParams={active.params}
            onParams={(params) => {
              const next = withPanelParams(layout, activeId, params);
              setLayout(next);
              onLayoutChange(next);
            }}
          />
        )}
      </div>
      <div className={styles.tabbar} role="tablist" aria-label="Paneller" onKeyDown={onTabKey}>
        {order.map((id) => {
          const panel = layout.panels[id];
          const type = panel?.contentComponent;
          return (
            <button
              key={id}
              id={`compact-tab-${id}`}
              type="button"
              role="tab"
              aria-selected={id === activeId}
              aria-controls="compact-stage"
              tabIndex={id === activeId ? 0 : -1}
              className={styles.tab}
              onClick={() => {
                setSelected(id);
              }}
            >
              {isPanelType(type) && <Icon name={panelCatalog[type].icon} />}
              <span className={styles.tabLabel}>{panel?.title ?? id}</span>
            </button>
          );
        })}
      </div>
    </div>
  );
}
