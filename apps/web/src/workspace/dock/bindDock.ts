import type { DockviewApi } from 'dockview-react';
import { notify } from '../../notices/noticeStore';
import type { LayoutShape } from '../layout/serialized';
import { linkGroupSchema } from '../panels/settings';
import { updateSession } from '../session';
import { addPanel, resizeFromKeyboard } from './dockCommands';
import { POPUP_BLOCKED_MESSAGE } from './popout';

/** How long after a pointer or key gesture a pure size change still counts as the user's doing. */
const GESTURE_GRACE_MS = 800;

interface DockHandlers {
  onLayoutChange: (layout: LayoutShape) => void;
  onSettled: (layout: LayoutShape) => void;
}

const nextFrame = () =>
  new Promise<void>((resolve) => {
    requestAnimationFrame(() => {
      resolve();
    });
  });

/** Pointer and key gestures inside the dock; Alt+Shift+arrows also resize the focused group. */
function trackGestures(api: DockviewApi, container: HTMLElement) {
  let pointerDown = false;
  let gestureUntil = 0;
  const onPointerDown = () => {
    pointerDown = true;
  };
  const onPointerUp = () => {
    if (!pointerDown) return;
    pointerDown = false;
    gestureUntil = performance.now() + GESTURE_GRACE_MS;
  };
  const onKeyDown = (event: KeyboardEvent) => {
    gestureUntil = performance.now() + GESTURE_GRACE_MS;
    if (resizeFromKeyboard(api, event)) event.preventDefault();
  };
  container.addEventListener('pointerdown', onPointerDown, true);
  window.addEventListener('pointerup', onPointerUp, true);
  container.addEventListener('keydown', onKeyDown, true);
  return {
    userIsActing: () => pointerDown || performance.now() < gestureUntil,
    dispose: () => {
      container.removeEventListener('pointerdown', onPointerDown, true);
      window.removeEventListener('pointerup', onPointerUp, true);
      container.removeEventListener('keydown', onKeyDown, true);
    },
  };
}

/** The top-bar search sends picks to the focused panel's group, or to A when that panel is unlinked. */
function shareActiveGroup(api: DockviewApi) {
  const group = linkGroupSchema.safeParse(api.activePanel?.params?.linkGroup).data;
  updateSession({ activeLinkGroup: group && group !== 'none' ? group : 'A' });
}

/**
 * On unload Dockview closes popout windows and re-docks their groups; that is not a layout the user chose.
 * A capture listener on window runs before Dockview's own (bubbling) beforeunload handler.
 */
function watchUnload() {
  let unloading = false;
  const onBeforeUnload = () => {
    unloading = true;
  };
  const onPageShow = () => {
    unloading = false;
  };
  window.addEventListener('beforeunload', onBeforeUnload, true);
  window.addEventListener('pageshow', onPageShow);
  return {
    isUnloading: () => unloading,
    dispose: () => {
      window.removeEventListener('beforeunload', onBeforeUnload, true);
      window.removeEventListener('pageshow', onPageShow);
    },
  };
}

/**
 * Wires a restored dock to the save pipeline. Two things never trigger a save: the restore itself (events are
 * ignored until it settles, popouts included) and pure geometry changes nobody made, such as a window resize —
 * otherwise two tabs of different sizes would overwrite each other just by being open.
 */
export function bindDock(api: DockviewApi, container: HTMLElement, handlers: DockHandlers): () => void {
  let ready = false;
  let cancelled = false;
  const unload = watchUnload();
  const gestures = trackGestures(api, container);
  const snapshot = () => api.toJSON() as unknown as LayoutShape;
  const syncActiveGroup = () => {
    shareActiveGroup(api);
  };

  const subscriptions = [
    api.onDidLayoutChange(({ reasons }) => {
      if (!ready || unload.isUnloading()) return;
      if (reasons.size === 1 && reasons.has('geometry') && !gestures.userIsActing()) return;
      handlers.onLayoutChange(snapshot());
      syncActiveGroup();
    }),
    api.onDidActivePanelChange(syncActiveGroup),
    api.onDidOpenPopoutWindowFail(() => {
      notify('warning', POPUP_BLOCKED_MESSAGE);
    }),
  ];
  updateSession({ viewCommands: { addPanel: addPanel.bind(null, api) } });

  void api.popoutRestorationPromise
    .then(nextFrame)
    .then(nextFrame)
    .then(() => {
      if (cancelled) return;
      ready = true;
      syncActiveGroup();
      handlers.onSettled(snapshot());
    });

  return () => {
    cancelled = true;
    for (const subscription of subscriptions) subscription.dispose();
    gestures.dispose();
    unload.dispose();
    updateSession({ viewCommands: null });
  };
}
