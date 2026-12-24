import { expect, test } from '@playwright/test';

const origin = process.env.FITNESS_TEST_GRAFANA_ORIGIN;
const syntheticLog = 'OPS-01 synthetic staging warning';

test('requires login and displays a collected synthetic log', async ({ page }, testInfo) => {
  test.skip(!origin, 'Requires an isolated Grafana stack with the synthetic log fixture.');

  const dashboard = new URL('/d/fitnessapp-logs/fitnessapp-logs', origin);
  expect(dashboard.protocol).toBe('https:');
  expect(dashboard.hostname).toBe('127.0.0.1');
  dashboard.searchParams.set('var-search', syntheticLog);
  const password = process.env.FITNESS_TEST_GRAFANA_PASSWORD;
  if (!password) throw new Error('Provide the isolated Grafana fixture password.');

  await page.goto(dashboard.href);
  await expect(page).toHaveURL(/\/login(?:\?|$)/);
  await page.locator('input[name="user"]').fill('operator');
  await page.locator('input[name="password"]').fill(password);
  await page.getByRole('button', { name: /^log in$/i }).click();
  await expect(page).toHaveURL(/\/d\/fitnessapp-logs\//);

  const entry = page.getByText(syntheticLog, { exact: true }).last();
  await expect(entry).toBeVisible({ timeout: 30_000 });
  await entry.scrollIntoViewIfNeeded();
  await page.screenshot({ path: testInfo.outputPath('grafana-synthetic-staging-log.png') });
});
