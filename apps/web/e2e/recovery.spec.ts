import { expect, test, type Page } from '@playwright/test';
import {
  addSymbol,
  chartCanvas,
  chooseInterval,
  connectionBadge,
  firstChart,
  lastPrice,
  placeFromTicket,
  region,
  register,
  setLimitPrice,
  showTab,
  ticket,
} from './helpers';
import { OwnStack } from './ownStack';

// plan-06 §5 test 7: the account and the chart come back to the same state after an API restart and a network cut.
const stack = new OwnStack(
  process.env.E2E_RECOVERY_API_URL ?? 'https://localhost:5183',
  `http://localhost:${process.env.E2E_RECOVERY_WEB_PORT ?? '5176'}`,
);
const MINUTE_MS = 60_000;
const BOUNDARY_MARGIN_MS = 2_000;
const OFFLINE_MS = 30_000;
const RECONNECT_TIMEOUT_MS = 90_000;
const FILL_TIMEOUT_MS = 45_000;
const FIRST_REQUEST_TIMEOUT_MS = 30_000;

test.use({ baseURL: stack.webUrl });
test.describe.configure({ mode: 'serial', timeout: 360_000 });

test.beforeAll(async () => {
  test.setTimeout(300_000);
  OwnStack.build();
  await stack.startApi();
  await stack.startWeb();
});

test.afterAll(() => {
  stack.stop();
});

interface AccountView {
  openOrder: string;
  positionQuantity: string;
  balance: string;
}

/** A filled 1-lot buy (a position) and a far-below limit buy that stays open, on a 1m THYAO chart. */
async function prepare(page: Page) {
  await register(page, undefined, FIRST_REQUEST_TIMEOUT_MS);
  await expect(connectionBadge(page)).toHaveText(/Bağlı$/);
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'thy', 'THYAO');
  await chooseInterval(firstChart(page), '1m');
  await watchlist.getByRole('row', { name: /^THYAO\b/ }).click();
  await expect(chartCanvas(firstChart(page))).toHaveAttribute('data-bar-count', /^[1-9]\d*$/);
  const price = await lastPrice(watchlist, 'THYAO');

  await setLimitPrice(ticket(page), price * 1.03);
  await placeFromTicket(page, '1');
  await expect(ticket(page).getByRole('status').filter({ hasText: 'Emir alındı' })).toBeVisible();
  const positions = await showTab(page, 'Pozisyonlar');
  await expect(positions.getByRole('row', { name: /^THYAO/ })).toBeVisible({ timeout: FILL_TIMEOUT_MS });

  await setLimitPrice(ticket(page), price * 0.5);
  await placeFromTicket(page, '10');
  await expect(ticket(page).getByRole('status').filter({ hasText: 'Emir alındı' })).toBeVisible();
  await expect((await showTab(page, 'Açık emirler')).getByRole('row', { name: /^THYAO/ })).toHaveCount(1);
}

// The three panels share one tab group: each is read while its own tab is showing.
async function readAccount(page: Page): Promise<AccountView> {
  const openOrder = (await showTab(page, 'Açık emirler')).getByRole('row', { name: /^THYAO/ });
  const openOrderText = (await openOrder.textContent()) ?? '';
  const position = (await showTab(page, 'Pozisyonlar')).getByRole('row', { name: /^THYAO/ });
  const positionQuantity = (await position.locator('td').first().textContent()) ?? '';
  const balance = (await showTab(page, 'Bakiye')).getByRole('row', { name: /^TRY/ });
  return { openOrder: openOrderText, positionQuantity, balance: (await balance.textContent()) ?? '' };
}

const drawn = async (page: Page) => {
  const canvas = chartCanvas(firstChart(page));
  return {
    count: Number(await canvas.getAttribute('data-bar-count')),
    last: Number(await canvas.getAttribute('data-last-bar')),
  };
};

/** One bar per minute on the 1m chart: as many new bars as minutes passed means none missing and none doubled. */
async function expectChartContinues(page: Page, before: { count: number; last: number }) {
  await expect
    .poll(async () => (await drawn(page)).last, { timeout: RECONNECT_TIMEOUT_MS })
    .toBeGreaterThan(before.last);
  const after = await drawn(page);
  expect(after.count - before.count).toBe((after.last - before.last) / 60);
}

async function waitPastMinuteBoundary(page: Page) {
  const nextMinute = Math.ceil(Date.now() / MINUTE_MS) * MINUTE_MS;
  await page.waitForTimeout(nextMinute - Date.now() + BOUNDARY_MARGIN_MS);
}

test('API yeniden başlatılınca grafik, açık emir, bakiye ve pozisyon aynı duruma döner', async ({ page }) => {
  await prepare(page);
  const account = await readAccount(page);
  const chart = await drawn(page);

  stack.stopApi();
  await expect(connectionBadge(page)).toHaveText(/Yeniden bağlanıyor$/);
  await waitPastMinuteBoundary(page);
  await stack.startApi();

  await expect(connectionBadge(page)).toHaveText(/Bağlı$/, { timeout: RECONNECT_TIMEOUT_MS });
  await expectChartContinues(page, chart);
  expect(await readAccount(page)).toEqual(account);
});

test('ağ 30 saniye kesilip açılınca aynı duruma döner, yinelenen veya hayalet bar oluşmaz', async ({
  page,
  context,
}) => {
  await prepare(page);
  const account = await readAccount(page);
  const chart = await drawn(page);

  await context.setOffline(true);
  await page.waitForTimeout(OFFLINE_MS);
  await context.setOffline(false);

  await expect(connectionBadge(page)).toHaveText(/Bağlı$/, { timeout: RECONNECT_TIMEOUT_MS });
  await expectChartContinues(page, chart);
  expect(await readAccount(page)).toEqual(account);
});
