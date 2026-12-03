import { describe, expect, it } from 'vitest';
import {
  RECONNECT_CAP_MS,
  RECONNECT_GIVE_UP_MS,
  RESTART_INTERVAL_MS,
  jittered,
  reconnectDelay,
  reconnectPolicy,
  restartDelay,
} from './backoff';

const fixed = (value: number) => () => value;
const LOWEST = fixed(0);
const HIGHEST = fixed(0.999_999);

describe('reconnect jitter', () => {
  it('spreads the first retry over 0–1 s', () => {
    expect(reconnectDelay(0, 0, LOWEST)).toBe(0);
    expect(reconnectDelay(0, 0, fixed(0.5))).toBe(500);
    expect(reconnectDelay(0, 0, HIGHEST)).toBe(1_000);
  });

  it('keeps later retries between half the target and the target', () => {
    const targets = [1_000, 2_000, 4_000, 8_000];
    targets.forEach((target, index) => {
      expect(reconnectDelay(index + 1, 0, LOWEST)).toBe(target / 2);
      expect(reconnectDelay(index + 1, 0, HIGHEST)).toBe(target);
    });
  });

  it('stays under the 10 s cap and gives up after 60 s', () => {
    expect(reconnectDelay(9, RECONNECT_GIVE_UP_MS - 1, LOWEST)).toBe(RECONNECT_CAP_MS / 2);
    expect(reconnectDelay(9, RECONNECT_GIVE_UP_MS - 1, HIGHEST)).toBe(RECONNECT_CAP_MS);
    expect(reconnectDelay(9, RECONNECT_GIVE_UP_MS, HIGHEST)).toBeNull();
  });

  it('jitters the restart after giving up', () => {
    expect(restartDelay(LOWEST)).toBe(RESTART_INTERVAL_MS / 2);
    expect(restartDelay(HIGHEST)).toBe(RESTART_INTERVAL_MS);
  });

  it('stays in range for Math.random as well', () => {
    for (let i = 0; i < 1_000; i++) {
      const delay = jittered(4_000);
      expect(delay).toBeGreaterThanOrEqual(2_000);
      expect(delay).toBeLessThanOrEqual(4_000);
    }
  });

  it('feeds the SignalR retry policy', () => {
    const policy = reconnectPolicy(fixed(0.5));
    expect(
      policy.nextRetryDelayInMilliseconds({
        previousRetryCount: 2,
        elapsedMilliseconds: 0,
        retryReason: new Error(),
      }),
    ).toBe(1_500);
  });
});
