import type { IRetryPolicy, RetryContext } from '@microsoft/signalr';

/** Returns a number in [0, 1); Math.random in the app, a fixed sequence in tests. */
export type RandomSource = () => number;

const RECONNECT_DELAYS_MS = [0, 1_000, 2_000, 4_000, 8_000];
const FIRST_RETRY_SPREAD_MS = 1_000;
export const RECONNECT_CAP_MS = 10_000;
/** After this long the automatic reconnect gives up and the bar says "Bağlantı koptu"; slow restarts continue. */
export const RECONNECT_GIVE_UP_MS = 60_000;
export const RESTART_INTERVAL_MS = 15_000;

/**
 * Equal jitter: a random point between half the target and the target. When the API restarts, every browser would
 * otherwise reconnect (and resync its snapshots) at the same instants.
 */
export function jittered(targetMs: number, random: RandomSource = Math.random): number {
  return Math.round(targetMs / 2 + random() * (targetMs / 2));
}

/** The first retry lands anywhere in 0–1 s, later ones at 50–100 % of 1, 2, 4, 8 s and then 10 s until 60 s pass. */
export function reconnectDelay(
  previousRetryCount: number,
  elapsedMilliseconds: number,
  random: RandomSource = Math.random,
): number | null {
  if (previousRetryCount === 0) return Math.round(random() * FIRST_RETRY_SPREAD_MS);
  const target =
    RECONNECT_DELAYS_MS[previousRetryCount] ??
    (elapsedMilliseconds < RECONNECT_GIVE_UP_MS ? RECONNECT_CAP_MS : null);
  return target === null ? null : jittered(target, random);
}

/** The pause before a fresh start once automatic reconnecting has given up. */
export function restartDelay(random: RandomSource = Math.random): number {
  return jittered(RESTART_INTERVAL_MS, random);
}

/** The reconnect policy every hub connection of the app uses. */
export function reconnectPolicy(random: RandomSource = Math.random): IRetryPolicy {
  return {
    nextRetryDelayInMilliseconds: ({ previousRetryCount, elapsedMilliseconds }: RetryContext) =>
      reconnectDelay(previousRetryCount, elapsedMilliseconds, random),
  };
}
