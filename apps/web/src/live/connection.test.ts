import { HubConnectionState, type HubConnection } from '@microsoft/signalr';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { notify } from '../notices/noticeStore';
import { CONNECTION_LIMIT_MESSAGE, MarketConnection } from './connection';

vi.mock('../notices/noticeStore', () => ({ notify: vi.fn() }));

class FakeHub {
  state = HubConnectionState.Disconnected;
  private readonly closed: ((error?: Error) => void)[] = [];
  start = vi.fn(() => {
    this.state = HubConnectionState.Connected;
    return Promise.resolve();
  });
  stop = vi.fn(() => {
    this.state = HubConnectionState.Disconnected;
    return Promise.resolve();
  });
  invoke = vi.fn(() => Promise.resolve({}));
  on = vi.fn();
  onreconnecting = vi.fn();
  onreconnected = vi.fn();
  onclose(handler: (error?: Error) => void): void {
    this.closed.push(handler);
  }
  close(error: Error): void {
    this.state = HubConnectionState.Disconnected;
    for (const handler of this.closed) handler(error);
  }
}

describe('MarketConnection', () => {
  let hub: FakeHub;
  let connection: MarketConnection;

  beforeEach(async () => {
    vi.useFakeTimers();
    hub = new FakeHub();
    connection = new MarketConnection(() => hub as unknown as HubConnection);
    connection.acquire();
    await vi.advanceTimersByTimeAsync(0);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.mocked(notify).mockClear();
  });

  it('warns and stops retrying when the server refuses the connection limit', async () => {
    hub.close(new Error('Server returned an error on close: HubException: connection_limit_reached: sınır'));
    await vi.advanceTimersByTimeAsync(120_000);

    expect(notify).toHaveBeenCalledWith('warning', CONNECTION_LIMIT_MESSAGE);
    expect(hub.start).toHaveBeenCalledTimes(1);
    expect(connection.getState()).toBe('disconnected');
  });

  it('keeps restarting after an ordinary close', async () => {
    hub.close(new Error('WebSocket closed with status code: 1006'));
    await vi.advanceTimersByTimeAsync(20_000);

    expect(notify).not.toHaveBeenCalled();
    expect(hub.start).toHaveBeenCalledTimes(2);
  });
});
