import { panelCatalog, titleFor } from '../panels/catalog';
import type { LinkGroup, PanelType, SettingsOf } from '../panels/settings';
import type { GridNode, LayoutShape, PanelState } from './serialized';

// Proportions on a 1600×900 reference grid; Dockview scales them to the real viewport on load.
const WIDTH = 1600;
const HEIGHT = 900;
const ACCOUNT_HEIGHT = 230;
const WATCHLIST_WIDTH = 300;
const SIDE_WIDTH = 340;
const DETAIL_HEIGHT = 300;

interface Seed<T extends PanelType = PanelType> {
  type: T;
  linkGroup: LinkGroup;
  settings?: Partial<SettingsOf<T>>;
}

function panelFactory(newId: () => string) {
  const titles: string[] = [];
  return <T extends PanelType>({ type, linkGroup, settings }: Seed<T>): PanelState => {
    const full = { ...panelCatalog[type].defaultSettings, ...settings } as SettingsOf<T>;
    const title = titleFor(type, full, titles);
    titles.push(title);
    return { id: newId(), contentComponent: type, title, params: { linkGroup, settings: full } };
  };
}

function leaf(id: string, panels: PanelState[], size: number): GridNode {
  const views = panels.map((panel) => panel.id);
  return { type: 'leaf', data: { id, views, activeView: views[0] }, size };
}

/**
 * The workspace a new user starts with: watchlist on the left, two charts in the middle, instrument detail
 * and order ticket on the right, account tabs along the bottom. Built as data so the compact view can show
 * it before Dockview ever mounts.
 */
export function createDefaultLayout(newId: () => string = () => crypto.randomUUID()): LayoutShape {
  const make = panelFactory(newId);
  const watchlist = make({ type: 'watchlist', linkGroup: 'A' });
  const intraday = make({ type: 'chart', linkGroup: 'A', settings: { interval: '15m' } });
  const daily = make({ type: 'chart', linkGroup: 'none', settings: { interval: '1d' } });
  const detail = make({ type: 'instrumentDetail', linkGroup: 'A' });
  const ticket = make({ type: 'orderEntry', linkGroup: 'A' });
  const account = [
    make({ type: 'orders', linkGroup: 'none', settings: { view: 'open' } }),
    make({ type: 'orders', linkGroup: 'none', settings: { view: 'history' } }),
    make({ type: 'fills', linkGroup: 'none' }),
    make({ type: 'positions', linkGroup: 'none' }),
    make({ type: 'balances', linkGroup: 'none' }),
  ];
  const topHeight = HEIGHT - ACCOUNT_HEIGHT;
  const centreWidth = WIDTH - WATCHLIST_WIDTH - SIDE_WIDTH;

  const panels = [watchlist, intraday, daily, detail, ticket, ...account];
  return {
    grid: {
      width: WIDTH,
      height: HEIGHT,
      orientation: 'VERTICAL',
      root: {
        type: 'branch',
        size: WIDTH,
        data: [
          {
            type: 'branch',
            size: topHeight,
            data: [
              leaf('1', [watchlist], WATCHLIST_WIDTH),
              {
                type: 'branch',
                size: centreWidth,
                data: [leaf('2', [intraday], topHeight / 2), leaf('3', [daily], topHeight / 2)],
              },
              {
                type: 'branch',
                size: SIDE_WIDTH,
                data: [leaf('4', [detail], DETAIL_HEIGHT), leaf('5', [ticket], topHeight - DETAIL_HEIGHT)],
              },
            ],
          },
          leaf('6', account, ACCOUNT_HEIGHT),
        ],
      },
    },
    panels: Object.fromEntries(panels.map((panel) => [panel.id, panel])),
    activeGroup: '2',
  };
}
