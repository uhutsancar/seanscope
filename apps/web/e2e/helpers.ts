import { randomUUID } from 'node:crypto';
import { expect, type Locator, type Page } from '@playwright/test';

export interface TestUser {
  email: string;
  secret: string;
}

export const uniqueUser = (): TestUser => ({
  email: `e2e-${randomUUID()}@example.test`,
  secret: `Pw-${randomUUID()}`,
});

export const DASHBOARD_URL = /\/dashboard\/[\w-]+$/;

export async function submitCredentials(page: Page, user: TestUser, action: string) {
  await page.getByLabel('E-posta').fill(user.email);
  await page.getByLabel('Parola', { exact: true }).fill(user.secret);
  await page.getByRole('button', { name: action }).click();
}

/** A freshly started API answers its first sign-up slowly (JIT, EF model, password hashing); pass a longer wait. */
export async function register(page: Page, user = uniqueUser(), timeout?: number): Promise<TestUser> {
  await page.goto('/register');
  await submitCredentials(page, user, 'Hesap oluştur');
  await expect(page).toHaveURL(DASHBOARD_URL, { timeout });
  await expect(region(page, /^Takip listesi/)).toBeVisible();
  return user;
}

export async function logout(page: Page) {
  await page.getByRole('button', { name: /^Hesap menüsü/ }).click();
  await page.getByRole('menuitem', { name: 'Çıkış yap', exact: true }).click();
  await expect(page).toHaveURL('/login');
}

// Dockview labels its group containers as regions too; the panel itself is the <section>.
export const region = (page: Page, name: RegExp) =>
  page.getByRole('region', { name }).and(page.locator('section'));

/** The two default charts: "Grafik" and "Grafik 2", optionally followed by ": SYMBOL, interval". */
export const firstChart = (page: Page) => region(page, /^Grafik(:.*)?$/);
export const secondChart = (page: Page) => region(page, /^Grafik 2(:.*)?$/);

export const groupOf = (page: Page, name: RegExp) =>
  page.locator('.dv-groupview').filter({ has: region(page, name) });

export const isWorkspaceSave = (method: string, url: string) =>
  method === 'PUT' && /\/api\/workspaces\/[\w-]+$/.test(new URL(url).pathname);

export const nextSave = (page: Page) =>
  page.waitForResponse((response) => isWorkspaceSave(response.request().method(), response.url()));

export async function chooseInterval(chart: ReturnType<typeof region>, interval: string) {
  await chart.getByRole('group', { name: 'Periyot' }).getByText(interval, { exact: true }).click();
}

export async function addSymbol(watchlist: Locator, query: string, symbol: string) {
  const input = watchlist.getByRole('combobox', { name: 'Listeye sembol ekle' });
  await input.fill(query);
  await expect(watchlist.getByRole('option', { name: new RegExp(`^${symbol}`) })).toBeVisible();
  await input.press('Enter');
  await expect(watchlist.getByRole('row', { name: new RegExp(`^${symbol}\\b`) })).toBeVisible();
}

/** The top bar's live connection badge ("Bağlı", "Yeniden bağlanıyor", "Bağlantı koptu"). */
export const connectionBadge = (page: Page) => page.locator('[data-connection]');

/** The Lightweight Charts host inside a chart panel; it carries what is drawn as data attributes. */
export const chartCanvas = (chart: Locator) => chart.locator('[data-bar-count]');

export const ticket = (page: Page) => region(page, /^Emir formu/);
export const tab = (page: Page, name: string) => page.getByRole('tab', { name, exact: true });
export const showTab = async (page: Page, name: string) => {
  await tab(page, name).click();
  return region(page, new RegExp(`^${name}$`));
};

/** The watchlist's last price for a symbol, as a number. */
export async function lastPrice(watchlist: Locator, symbol: string): Promise<number> {
  const row = watchlist.getByRole('row', { name: new RegExp(`^${symbol}\\b`) });
  await expect(row.locator('[data-live]')).toBeVisible();
  const text = (await row.locator('[data-live]').textContent()) ?? '';
  return Number(text.replaceAll('.', '').replace(',', '.'));
}

/** Types an off-tick price and lets the stepper snap it one tick up: always a valid limit. */
export async function setLimitPrice(form: Locator, price: number) {
  await form.getByLabel('Limit fiyat').fill(price.toFixed(3).replace('.', ','));
  await form.getByRole('button', { name: 'Fiyatı bir adım artır' }).click();
}

export async function placeFromTicket(page: Page, quantity: string) {
  const form = ticket(page);
  await form.getByLabel('Adet').fill(quantity);
  await form.getByRole('button', { name: /emrini incele$/ }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByText('THYAO (BIST)')).toBeVisible();
  await expect(dialog.getByText('Tahmini tutar')).toBeVisible();
  await expect(dialog.getByText('TRY', { exact: true })).toBeVisible();
  await dialog.getByRole('button', { name: 'Onayla ve gönder' }).click();
  return dialog;
}
