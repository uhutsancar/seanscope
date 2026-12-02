import type { SaveResult, Workspace, WorkspaceChange } from '../api';
import type { LayoutShape } from './serialized';

export const SAVE_DEBOUNCE_MS = 1000;

export type SaveStatus = 'idle' | 'pending' | 'saving' | 'error' | 'conflict';

export interface SaverSnapshot {
  status: SaveStatus;
  conflict: Workspace | null;
}

interface Timers {
  setTimeout: (callback: () => void, ms: number) => number;
  clearTimeout: (handle: number) => void;
}

export interface LayoutSaverOptions {
  version: number;
  send: (change: WorkspaceChange, version: number, options: { keepalive: boolean }) => Promise<SaveResult>;
  onSnapshot: (snapshot: SaverSnapshot) => void;
  onSaved: (workspace: Workspace) => void;
  debounceMs?: number;
  timers?: Timers;
}

/**
 * One PUT at a time, carrying the latest state. Changes inside the debounce window collapse into one request;
 * a change that arrives mid-flight waits and goes next. A 409 stops all saving until the user decides,
 * so a stale tab can never silently replace a newer layout.
 */
export class LayoutSaver {
  private version: number;
  private layout: LayoutShape | null = null;
  private name: string | null = null;
  private lastSavedLayout: string | null = null;
  private timer: number | null = null;
  private inFlight = false;
  private snapshot: SaverSnapshot = { status: 'idle', conflict: null };
  private readonly options: LayoutSaverOptions;
  private readonly timers: Timers;

  constructor(options: LayoutSaverOptions) {
    this.options = options;
    this.version = options.version;
    this.timers = options.timers ?? {
      setTimeout: (callback, ms) => window.setTimeout(callback, ms),
      clearTimeout: (handle) => {
        window.clearTimeout(handle);
      },
    };
  }

  /** The state the server already holds; an unchanged layout is never sent again. */
  setBaseline(layout: LayoutShape): void {
    this.lastSavedLayout = JSON.stringify(layout);
  }

  scheduleLayout(layout: LayoutShape): void {
    this.layout = layout;
    if (this.snapshot.conflict) return;
    this.publish('pending');
    this.restartTimer();
  }

  rename(name: string): void {
    this.name = name;
    if (!this.snapshot.conflict) void this.flush();
  }

  /** "Benimkiyle üzerine yaz": the next save targets the version the server reported. */
  overwrite(currentLayout: LayoutShape): void {
    const conflict = this.snapshot.conflict;
    if (!conflict) return;
    this.version = conflict.version;
    this.lastSavedLayout = null;
    this.layout = currentLayout;
    this.publish('pending', null);
    void this.flush();
  }

  /** "Sunucudakini yükle": local edits are dropped and the server's state becomes the baseline. */
  acceptServer(current: Workspace): void {
    this.cancelTimer();
    this.version = current.version;
    this.layout = null;
    this.name = null;
    this.publish('idle', null);
  }

  /** Sends whatever is still waiting, e.g. when the view unmounts or the page is hidden. */
  flushNow(options: { keepalive: boolean }): void {
    if (this.timer !== null) void this.flush(options.keepalive);
  }

  retry(): void {
    void this.flush();
  }

  private restartTimer(): void {
    this.cancelTimer();
    this.timer = this.timers.setTimeout(() => {
      this.timer = null;
      void this.flush();
    }, this.options.debounceMs ?? SAVE_DEBOUNCE_MS);
  }

  private cancelTimer(): void {
    if (this.timer === null) return;
    this.timers.clearTimeout(this.timer);
    this.timer = null;
  }

  private takeChange(): { change: WorkspaceChange; layoutJson: string | null } | null {
    const layoutJson = this.layout ? JSON.stringify(this.layout) : null;
    const change: WorkspaceChange = {};
    if (this.layout && layoutJson !== this.lastSavedLayout) change.layout = this.layout;
    if (this.name !== null) change.name = this.name;
    this.layout = null;
    this.name = null;
    return change.layout || change.name !== undefined ? { change, layoutJson } : null;
  }

  private async flush(keepalive = false): Promise<void> {
    this.cancelTimer();
    if (this.inFlight || this.snapshot.conflict) return;
    const taken = this.takeChange();
    if (!taken) {
      this.publish('idle');
      return;
    }
    this.inFlight = true;
    this.publish('saving');
    const outcome = await this.send(taken.change, keepalive);
    this.inFlight = false;
    if (outcome !== 'saved') {
      this.restore(taken.change);
      return;
    }
    if (taken.change.layout) this.lastSavedLayout = taken.layoutJson;
    const queued = this.layout !== null || this.name !== null;
    if (!queued) this.publish('idle');
    else if (this.timer === null) void this.flush();
    else this.publish('pending');
  }

  private async send(change: WorkspaceChange, keepalive: boolean): Promise<'saved' | 'conflict' | 'error'> {
    try {
      const result = await this.options.send(change, this.version, { keepalive });
      if (result.kind === 'conflict') {
        this.publish('conflict', result.current);
        return 'conflict';
      }
      this.version = result.workspace.version;
      this.options.onSaved(result.workspace);
      return 'saved';
    } catch {
      this.publish('error');
      return 'error';
    }
  }

  private restore(change: WorkspaceChange): void {
    this.layout ??= change.layout ?? null;
    this.name ??= change.name ?? null;
  }

  private publish(status: SaveStatus, conflict: Workspace | null = this.snapshot.conflict): void {
    if (this.snapshot.status === status && this.snapshot.conflict === conflict) return;
    this.snapshot = { status, conflict };
    this.options.onSnapshot(this.snapshot);
  }
}
