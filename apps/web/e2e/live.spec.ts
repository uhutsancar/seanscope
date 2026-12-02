import { expect, test, type Locator, type Page } from '@playwright/test';
import {
  addSymbol,
  chartCanvas,
  chooseInterval,
  connectionBadge,
  firstChart,
  groupOf,
  region,
  register,
  secondChart,
} from './helpers';

const PRICES_FLOW_TIMEOUT_MS = 30_000;
const QUIET_AFTER_GESTURE_MS = 1_500;

/** The "Son" column of every row (symbol, market, then last price). */
const rowPrices = (watchlist: Locator) =>
  watchlist.locator('[role=row] > [role=gridcell]:nth-child(3)').allTextContents();

async function expectFilled(chart: Locator, interval: string) {
  await expect(chartCanvas(chart)).toHaveAttribute('data-bar-count', /^[1-9]\d*$/);
  await expect(chart.getByText(interval, { exact: true }).last()).toBeVisible();
  await expect(chart.getByText('Sentetik')).toBeVisible();
}

function barRequests(page: Page): string[] {
  const seen: string[] = [];
  page.on('request', (request) => {
    if (new URL(request.url()).pathname === '/api/bars') seen.push(request.url());
  });
  return seen;
}

test('THYAO 5m ve AAPL 1d grafikleri dolar, etiket Sentetik, liste fiyatları akar', async ({ page }) => {
  await register(page);
  await expect(connectionBadge(page)).toHaveText(/Bağlı$/);
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'thy', 'THYAO');
  await addSymbol(watchlist, 'apple', 'AAPL');
  await addSymbol(watchlist, 'msft', 'MSFT');

  // THYAO 5m on the first chart (group A), then the first chart keeps it while it leaves the group.
  await chooseInterval(firstChart(page), '5m');
  await watchlist.getByRole('row', { name: /^THYAO\b/ }).click();
  await expectFilled(firstChart(page), '5m');
  await firstChart(page).getByLabel('Bağlantı grubu').selectOption('none');

  // AAPL 1d on the second chart through group A.
  await secondChart(page).getByLabel('Bağlantı grubu').selectOption('A');
  await chooseInterval(secondChart(page), '1d');
  await watchlist.getByRole('row', { name: /^AAPL\b/ }).click();
  await expectFilled(secondChart(page), '1d');
  await expect(firstChart(page).getByRole('heading', { name: 'THYAO' })).toBeVisible();

  // Watchlist rows carry live prices that keep moving.
  await expect(watchlist.getByRole('row', { name: /^AAPL\b/ })).toContainText('Sentetik');
  const first = await rowPrices(watchlist);
  expect(first.every((price) => /\d/.test(price))).toBe(true);
  await expect
    .poll(async () => (await rowPrices(watchlist)).join('|'), { timeout: PRICES_FLOW_TIMEOUT_MS })
    .not.toBe(first.join('|'));
});

test('panel sürükleme ve boyutlandırma geçmişi yeniden istemez', async ({ page }) => {
  await register(page);
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'thy', 'THYAO');
  await watchlist.getByRole('row', { name: /^THYAO\b/ }).click();
  await expectFilled(firstChart(page), '15m');

  const seen = barRequests(page);
  const detailTab = page.getByRole('tab', { name: 'Varlık detayı' });
  const chartContent = groupOf(page, /^Grafik(:.*)?$/).locator('.dv-content-container');
  const content = await chartContent.boundingBox();
  if (!content) throw new Error('chart group has no box');
  await detailTab.dragTo(chartContent, {
    targetPosition: { x: content.width * 0.95, y: content.height / 2 },
  });

  const chartGroup = groupOf(page, /^Grafik(:.*)?$/);
  const box = await chartGroup.boundingBox();
  if (!box) throw new Error('chart group has no box');
  const x = box.x + box.width / 2;
  const y = box.y + box.height + 3;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x, y + 80, { steps: 10 });
  await page.mouse.up();
  await page.waitForTimeout(QUIET_AFTER_GESTURE_MS);

  expect(seen).toEqual([]);
  await expect(chartCanvas(firstChart(page))).toHaveAttribute('data-bar-count', /^[1-9]\d*$/);
});
