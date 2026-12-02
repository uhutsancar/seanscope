import { expect, test } from '@playwright/test';
import { groupOf, nextSave, region, register, secondChart } from './helpers';

const BLOCKED = /ayrı pencereyi engelledi/;

test('panel grubu ayrı pencereye alınır ve yenilemede geri açılır', async ({ page }) => {
  await register(page);
  const popup = page.waitForEvent('popup');
  const saved = nextSave(page);
  await groupOf(page, /^Grafik 2/)
    .getByRole('button', { name: 'Ayrı pencereye al' })
    .click();

  const popoutWindow = await popup;
  await expect(secondChart(popoutWindow)).toBeVisible();
  await expect(secondChart(page)).toHaveCount(0);
  expect((await saved).status()).toBe(200);

  const reopened = page.waitForEvent('popup');
  await page.reload();
  await expect(secondChart(await reopened)).toBeVisible();
  await expect(secondChart(page)).toHaveCount(0);
});

test('tarayıcı açılır pencereyi engellerse panel ana pencerede kalır ve uyarı görünür', async ({ page }) => {
  await register(page);
  const saved = nextSave(page);
  const popup = page.waitForEvent('popup');
  await groupOf(page, /^Grafik 2/)
    .getByRole('button', { name: 'Ayrı pencereye al' })
    .click();
  await popup;
  await saved;

  // A popup blocker answers window.open with null; the e2e tsconfig has no DOM types, so the stub is a string.
  await page.addInitScript({ content: 'window.open = () => null;' });
  await page.reload();
  await expect(secondChart(page)).toBeVisible();
  await expect(page.getByText(BLOCKED)).toBeVisible();

  await groupOf(page, /^Grafik(:.*)?$/)
    .getByRole('button', { name: 'Ayrı pencereye al' })
    .click();
  await expect(region(page, /^Grafik(:.*)?$/)).toBeVisible();
  await expect(page.getByText(BLOCKED)).toBeVisible();
});
