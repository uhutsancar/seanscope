import { HubConnectionState, type HubConnection } from '@microsoft/signalr';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { signalConnectionLost } from '../api/sessionSignals';
import { notify } from '../notices/noticeStore';
import { CONNECTION_LIMIT_MESSAGE, MarketConnection } from './connection';

vi.mock('../notices/noticeStore', () => ({ notify: vi.fn() }));
vi.mock('../api/sessionSignals', () => ({ signalConnectionLost: vi.fn() }));

class FakeHub {
  state = HubConnectionState.Disconnected;
  private readonly closed: ((error?: Error) => void)[] = [];
  private readonly reconnecting: ((error?: Error) => void)[] = [];
  refuseStart = false;
  start = vi.fn(() => {
    if (this.refuseStart) return Promise.reject(new Error('WebSocket failed to connect.'));
    this.state = HubConnectionState.Connected;
    return Promise.resolve();
  });
  stop = vi.fn(() => {
    this.state = HubConnectionState.Disconnected;
    return Promise.resolve();
  });
  invoke = vi.fn(() => Promise.resolve({}));
  on = vi.fn();
  onreconnecting(handler: (error?: Error) => void): void {
    this.reconnecting.push(handler);
  }
  onreconnected = vi.fn();
  onclose(handler: (error?: Error) => void): void {
    this.closed.push(handler);
  }
  close(error: Error): void {
    this.state = HubConnectionState.Disconnected;
    for (const handler of this.closed) handler(error);
  }
  drop(error: Error): void {
    this.state = HubConnectionState.Reconnecting;
    for (const handler of this.reconnecting) handler(error);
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
    vi.mocked(signalConnectionLost).mockClear();
  });

  it('warns and stops retrying when the server refuses the connection limit', async () => {
    hub.close(new Error('Server returned an error on close: HubException: connection_limit_reached: sınır'));
    await vi.advanceTimersByTimeAsync(120_000);

    expect(notify).toHaveBeenCalledWith('warning', CONNECTION_LIMIT_MESSAGE);
    expect(hub.start).toHaveBeenCalledTimes(1);
    expect(connection.getState()).toBe('disconnected');
    expect(signalConnectionLost).not.toHaveBeenCalled();
  });

  // The server closes the connections of a session that ended elsewhere, and a browser WebSocket hides the 401
  // that refuses the next one: each drop and each failed start asks the session module to check.
  it('asks for a session check when the connection drops, closes or cannot start again', async () => {
    hub.drop(new Error('WebSocket closed with status code: 1006'));
    expect(signalConnectionLost).toHaveBeenCalledTimes(1);

    hub.refuseStart = true;
    hub.close(new Error('WebSocket closed with status code: 1006'));
    expect(signalConnectionLost).toHaveBeenCalledTimes(2);

    await vi.advanceTimersByTimeAsync(20_000);
    expect(hub.start).toHaveBeenCalledTimes(2);
    expect(signalConnectionLost).toHaveBeenCalledTimes(3);
  });

  it('keeps restarting after an ordinary close', async () => {
    hub.close(new Error('WebSocket closed with status code: 1006'));
    await vi.advanceTimersByTimeAsync(20_000);

    expect(notify).not.toHaveBeenCalled();
    expect(hub.start).toHaveBeenCalledTimes(2);
  });
});
