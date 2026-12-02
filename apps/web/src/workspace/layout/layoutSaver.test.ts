import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { SaveResult, Workspace, WorkspaceChange } from '../api';
import { createDefaultLayout } from './defaultLayout';
import { LayoutSaver, SAVE_DEBOUNCE_MS, type SaverSnapshot } from './layoutSaver';
import type { LayoutShape } from './serialized';

const workspace = (version: number, layout: unknown = null): Workspace => ({
  id: 'ws',
  name: 'Ana',
  position: 0,
  version,
  updatedAt: '2026-11-26T20:00:00Z',
  layoutSchemaVersion: 1,
  layout,
});

function layoutWith(marker: string): LayoutShape {
  const layout = createDefaultLayout(() => crypto.randomUUID());
  return { ...layout, activeGroup: marker };
}

interface Call {
  change: WorkspaceChange;
  version: number;
  resolve: (result: SaveResult) => void;
}

function setup(version = 1) {
  const calls: Call[] = [];
  const snapshots: SaverSnapshot[] = [];
  const saver = new LayoutSaver({
    version,
    send: (change, sentVersion) =>
      new Promise<SaveResult>((resolve) => {
        calls.push({ change, version: sentVersion, resolve });
      }),
    onSnapshot: (snapshot) => snapshots.push(snapshot),
    onSaved: () => undefined,
    timers: {
      setTimeout: (callback, ms) => window.setTimeout(callback, ms),
      clearTimeout: (handle) => {
        window.clearTimeout(handle);
      },
    },
  });
  return { saver, calls, snapshots };
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('LayoutSaver', () => {
  it('collapses changes inside the debounce window into one PUT carrying the latest layout', async () => {
    const { saver, calls } = setup();
    const latest = layoutWith('3');

    saver.scheduleLayout(layoutWith('1'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS / 2);
    saver.scheduleLayout(layoutWith('2'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS / 2);
    saver.scheduleLayout(latest);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS - 1);
    expect(calls).toHaveLength(0);
    await vi.advanceTimersByTimeAsync(1);

    expect(calls).toHaveLength(1);
    expect(calls[0]?.change.layout).toBe(latest);
    expect(calls[0]?.version).toBe(1);
  });

  it('never sends in parallel: a change made mid-flight waits and goes next with the new version', async () => {
    const { saver, calls } = setup();
    saver.scheduleLayout(layoutWith('1'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    const queued = layoutWith('2');

    saver.scheduleLayout(queued);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS * 3);
    expect(calls).toHaveLength(1);
    calls[0]?.resolve({ kind: 'saved', workspace: workspace(2) });
    await vi.advanceTimersByTimeAsync(0);

    expect(calls).toHaveLength(2);
    expect(calls[1]?.change.layout).toBe(queued);
    expect(calls[1]?.version).toBe(2);
  });

  it('does not resend a layout the server already holds', async () => {
    const { saver, calls } = setup();
    const layout = layoutWith('1');
    saver.setBaseline(layout);

    saver.scheduleLayout(structuredClone(layout));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);

    expect(calls).toHaveLength(0);
  });

  it('stops on a version conflict until the user picks a side, then overwrites with the server version', async () => {
    const { saver, calls, snapshots } = setup(1);
    saver.scheduleLayout(layoutWith('1'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    calls[0]?.resolve({ kind: 'conflict', current: workspace(5) });
    await vi.advanceTimersByTimeAsync(0);

    saver.scheduleLayout(layoutWith('2'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS * 2);
    expect(calls).toHaveLength(1);
    expect(snapshots.at(-1)).toMatchObject({ status: 'conflict', conflict: { version: 5 } });

    const mine = layoutWith('mine');
    saver.overwrite(mine);
    await vi.advanceTimersByTimeAsync(0);
    expect(calls).toHaveLength(2);
    expect(calls[1]).toMatchObject({ version: 5, change: { layout: mine } });
  });

  it('drops local edits when the server copy is accepted', async () => {
    const { saver, calls, snapshots } = setup(1);
    saver.scheduleLayout(layoutWith('1'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    calls[0]?.resolve({ kind: 'conflict', current: workspace(7) });
    await vi.advanceTimersByTimeAsync(0);

    saver.acceptServer(workspace(7));
    saver.scheduleLayout(layoutWith('after'));
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);

    expect(snapshots.at(-1)?.conflict).toBeNull();
    expect(calls[1]?.version).toBe(7);
  });

  it('sends a rename at once, without waiting for the debounce', async () => {
    const { saver, calls } = setup(3);

    saver.rename('Gece seansı');
    await vi.advanceTimersByTimeAsync(0);

    expect(calls).toHaveLength(1);
    expect(calls[0]).toMatchObject({ version: 3, change: { name: 'Gece seansı' } });
  });
});
