import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Instrument } from '../../catalog/instruments';
import { ChartPanel } from '../panels/ChartPanel';
import type { PanelParams } from '../panels/settings';
import { applyPatch } from '../panels/types';
import { createLinkGroupStore, useLinkGroups } from './linkGroupStore';

// These tests are about which symbol and interval each chart panel holds, not about drawing: jsdom has no canvas.
vi.mock('../panels/chart/LiveChart', () => ({ LiveChart: () => null }));

const AAPL: Instrument = {
  id: '0199b6a1-7c3e-7000-8000-0000000000a1',
  code: 'US:AAPL',
  symbol: 'AAPL',
  market: 'US',
  name: 'Apple Inc.',
  currency: 'USD',
};
const THYAO: Instrument = {
  ...AAPL,
  id: '0199b6a1-7c3e-7000-8000-0000000000b2',
  code: 'BIST:THYAO',
  symbol: 'THYAO',
  market: 'BIST',
};

function Chart({ title, initial }: { title: string; initial: PanelParams<'chart'> }) {
  const [params, setParams] = useState(initial);
  return (
    <ChartPanel
      panelId={title}
      title={title}
      params={params}
      update={(patch) => {
        setParams((current) => applyPatch(current, patch));
      }}
    />
  );
}

function renderCharts(charts: { title: string; params: PanelParams<'chart'> }[]) {
  const client = new QueryClient();
  for (const instrument of [AAPL, THYAO]) client.setQueryData(['instrument', instrument.id], instrument);
  render(
    <QueryClientProvider client={client}>
      {charts.map((chart) => (
        <Chart key={chart.title} title={chart.title} initial={chart.params} />
      ))}
    </QueryClientProvider>,
  );
}

const chart = (interval: '5m' | '1d', linkGroup: 'A' | 'none', instrumentId: string | null = null) =>
  ({ linkGroup, settings: { instrumentId, interval, chartType: 'candles' } }) as const;
const region = (name: RegExp) => screen.getByRole('region', { name });
const checkedInterval = (panel: HTMLElement) =>
  within(within(panel).getByRole('group', { name: 'Periyot' }))
    .getAllByRole<HTMLInputElement>('radio')
    .find((radio) => radio.checked)?.value;

beforeEach(() => {
  window.localStorage.clear();
  useLinkGroups.getState().open(`workspace-${crypto.randomUUID()}`);
});

describe('link groups', () => {
  it('moves every chart of a group to the chosen symbol while each keeps its own interval', () => {
    renderCharts([
      { title: 'Grafik', params: chart('5m', 'A') },
      { title: 'Grafik 2', params: chart('1d', 'A') },
    ]);

    act(() => {
      useLinkGroups.getState().select('A', AAPL.id);
    });

    const first = region(/^Grafik: AAPL/);
    const second = region(/^Grafik 2: AAPL/);
    expect(within(first).getByRole('heading').textContent).toBe('AAPL');
    expect(within(second).getByRole('heading').textContent).toBe('AAPL');
    expect(checkedInterval(first)).toBe('5m');
    expect(checkedInterval(second)).toBe('1d');
  });

  it('leaves an unlinked chart on its own symbol', () => {
    renderCharts([
      { title: 'Grafik', params: chart('5m', 'A') },
      { title: 'Grafik 2', params: chart('1d', 'none', THYAO.id) },
    ]);

    act(() => {
      useLinkGroups.getState().select('A', AAPL.id);
    });

    expect(within(region(/^Grafik 2/)).getByRole('heading').textContent).toBe('THYAO');
  });

  it('syncs other windows through the channel and ignores messages for another workspace', () => {
    const sent: unknown[] = [];
    let deliver: (message: unknown) => void = () => undefined;
    const store = createLinkGroupStore({
      storage: null,
      connect: (onMessage) => {
        deliver = onMessage;
        return { postMessage: (message) => sent.push(message) };
      },
    });
    store.getState().open('ws-1');

    store.getState().select('B', AAPL.id);
    deliver({ workspaceId: 'ws-2', group: 'A', instrumentId: THYAO.id });
    deliver({ workspaceId: 'ws-1', group: 'C', instrumentId: THYAO.id });

    expect(sent).toEqual([{ workspaceId: 'ws-1', group: 'B', instrumentId: AAPL.id }]);
    expect(store.getState().linkGroups).toEqual({ A: null, B: AAPL.id, C: THYAO.id, D: null });
  });

  it('restores the selection a viewer left on a workspace', () => {
    const storage = { data: new Map<string, string>(), getItem: vi.fn(), setItem: vi.fn() };
    storage.getItem.mockImplementation((key: string) => storage.data.get(key) ?? null);
    storage.setItem.mockImplementation((key: string, value: string) => storage.data.set(key, value));
    const first = createLinkGroupStore({ storage, connect: () => null });
    first.getState().open('ws-1');
    first.getState().select('A', AAPL.id);

    const reopened = createLinkGroupStore({ storage, connect: () => null });
    reopened.getState().open('ws-1');

    expect(reopened.getState().linkGroups.A).toBe(AAPL.id);
  });
});
