import { renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { marketConnection } from './connection';
import { useMarketConnection } from './feedStatus';

function setVisibility(state: DocumentVisibilityState) {
  Object.defineProperty(document, 'visibilityState', { configurable: true, value: state });
  document.dispatchEvent(new Event('visibilitychange'));
}

describe('background tab resync (plan-06 §4)', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('asks for fresh snapshots only after a long stay in the background', () => {
    vi.spyOn(marketConnection, 'acquire').mockReturnValue(() => undefined);
    const resync = vi.spyOn(marketConnection, 'resync').mockImplementation(() => undefined);
    vi.useFakeTimers({ toFake: ['Date'] });
    const { unmount } = renderHook(() => {
      useMarketConnection();
    });

    vi.setSystemTime(1_000);
    setVisibility('hidden');
    vi.setSystemTime(5_000);
    setVisibility('visible');
    expect(resync).not.toHaveBeenCalled();

    setVisibility('hidden');
    vi.setSystemTime(40_000);
    setVisibility('visible');
    expect(resync).toHaveBeenCalledTimes(1);
    unmount();
  });
});
