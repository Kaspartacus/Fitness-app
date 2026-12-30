import { randomUUID } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';
import { expect, test as base } from '@playwright/test';
import { fillTestPassword } from './test-password.mjs';

const password = process.env.FITNESS_BROWSER_PASSWORD;
const adminEmail = 'browser-admin@example.test';

async function screenshot(page, testInfo, name) {
  await page.screenshot({
    path: testInfo.outputPath(`${name}.png`),
    mask: [page.locator('input[type="password"], input[type="email"], input[autocomplete="email"]')],
    animations: 'disabled',
    timeout: 4000,
  });
}

const test = base.extend({
  evidence: async ({ page, baseURL }, use, testInfo) => {
    await page.context().route('**/*', (route) =>
      new URL(route.request().url()).origin === baseURL ? route.continue() : route.abort());

    const steps = [];
    await use({
      screenshot: (name) => screenshot(page, testInfo, name),
      step: (name, action) => base.step(name, async () => {
        const step = { name, status: 'started' };
        steps.push(step);
        const start = Date.now();
        try {
          await action();
          step.status = 'passed';
        } catch (error) {
          step.status = 'failed';
          throw error;
        } finally {
          step.durationMs = Date.now() - start;
        }
      }),
    });

    if (testInfo.status !== 'passed') {
      await writeFile(testInfo.outputPath('failure-trace.json'), JSON.stringify({
        project: testInfo.project.name,
        status: testInfo.status,
        expectedStatus: testInfo.expectedStatus,
        steps,
      }, null, 2) + '\n');
      if (!page.isClosed()) await screenshot(page, testInfo, 'failure');
    }
  },
});

async function submitLogin(page, email) {
  await page.getByLabel('E-mail', { exact: true }).fill(email);
  await fillTestPassword(page.getByLabel('Adgangskode', { exact: true }), password);
  await page.getByRole('button', { name: 'Log ind', exact: true }).click();
}

function trainingReflection(page) {
  return page.getByRole('dialog', { name: 'Hvordan gik træningen?' });
}

async function openDiaryEditor(page, code, evidence) {
  const stateResponse = page.waitForResponse(response => response.ok() &&
    new URL(response.url()).pathname === '/api/diary/state');
  await page.goto('/dagbog');
  const state = await (await stateResponse).json();
  if (code !== undefined) {
    expect(state.protected).toBe(true);
    expect(state.unlocked).toBe(false);
    await expect(page.getByRole('heading', { name: 'Din dagbog er lukket' })).toBeVisible();
    const codeInput = page.getByLabel('Dagbogskode', { exact: true });
    await expect(codeInput).toHaveAttribute('type', 'password');
    await expect(page.getByRole('region', { name: 'Træningsrefleksioner' })).toHaveCount(0);
    await evidence.screenshot('diary-reflection-running-locked');
    await fillTestPassword(codeInput, code);
    await page.getByRole('button', { name: 'Lås op', exact: true }).click();
  } else if (!state.initialized) {
    await page.getByRole('button', { name: 'Fortsæt uden Dagbogskode' }).click();
  }
  return page.getByRole('textbox', { name: 'Hvordan har din dag været?' });
}

async function saveRunningPlan(page, planHeading) {
  const saved = page.waitForResponse(response => response.ok() &&
    ['POST', 'PUT'].includes(response.request().method()) &&
    /^\/api\/running\/plans(?:\/[0-9a-f-]{36})?$/.test(new URL(response.url()).pathname));
  await page.getByRole('button', { name: 'Opret løbeplan', exact: true }).click();
  const replace = page.getByRole('alertdialog', { name: 'Erstat aktiv løbeplan?' });
  await expect(replace.or(planHeading)).toBeVisible();
  if (await replace.isVisible()) {
    await replace.getByRole('button', { name: 'Erstat plan', exact: true }).click();
  }
  await expect(page).toHaveURL('/loeb/plan');
  await expect(planHeading).toBeVisible();
  return (await saved).json();
}

async function expectStrength(page) {
  await expect(page).toHaveURL('/styrke');
  await expect(page.getByRole('heading', { name: 'Styrketræning', exact: true })).toBeVisible();
  await expect(page.getByText('Mine programmer', { exact: true })).toBeVisible();
}

async function expectAnnualOverviewLayout(page, year, summary) {
  const overview = page.locator('.progression-overview');
  const tabs = page.getByRole('navigation', { name: 'Progression', exact: true });
  await expect(year).toBeInViewport({ ratio: 1 });
  await expect(summary).toBeInViewport({ ratio: 1 });
  await expect(overview.getByRole('group', { name: 'Vælg år' })).toBeVisible();
  await expect(overview.getByRole('region')).toBeVisible();
  await expect(tabs.locator('[aria-current="page"]')).toHaveCount(1);
  const [tabBox, yearBox, overviewBox, summaryBox] = await Promise.all([
    tabs.boundingBox(), year.boundingBox(), overview.boundingBox(), summary.boundingBox(),
  ]);
  const center = box => box.x + box.width / 2;
  expect(Math.abs(center(tabBox) - center(overviewBox))).toBeLessThan(2);
  const stacksRunningOverview = page.viewportSize().width < 672 &&
    await overview.getByRole('region', { name: 'Årets løb' }).count() === 1;
  if (stacksRunningOverview) {
    expect(Math.abs(center(yearBox) - center(overviewBox))).toBeLessThan(2);
    expect(summaryBox.y).toBeGreaterThanOrEqual(yearBox.y + yearBox.height);
  } else {
    expect(summaryBox.x).toBeGreaterThanOrEqual(yearBox.x + yearBox.width);
    expect(Math.abs(summaryBox.y + summaryBox.height / 2 - (yearBox.y + yearBox.height / 2))).toBeLessThan(2);
  }
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
}

test('see annual running progression and keep the year across tabs', async ({ page, evidence }, testInfo) => {
  const currentYear = Number(new Intl.DateTimeFormat('en', { timeZone: 'Europe/Copenhagen', year: 'numeric' }).format(new Date()));
  const selectedYear = currentYear - 2;
  const title = page.getByRole('heading', { name: 'Progression', exact: true });
  const year = page.getByRole('group', { name: 'Vælg år' });
  const summary = page.getByRole('region', { name: 'Årets løb' });
  const tabs = page.getByRole('navigation', { name: 'Progression', exact: true });

  await evidence.step('Open Progression from Settings and select the historical running year', async () => {
    await page.goto('/login');
    const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    const { accessToken } = await (await login).json();
    const headers = { Authorization: `Bearer ${accessToken}` };
    const runs = [
      ['1', `${selectedYear}-12-31`, 9.5],
      ['2', `${selectedYear}-12-31`, 10.1],
      ['3', `${selectedYear + 1}-01-01`, 10.6],
    ];
    for (const [number, date, distanceKm] of runs) {
      const saved = await page.request.post('/api/running/results/manual', {
        headers, data: {
          completionId: `594a67c7-4660-42bc-b53b-07b14a5f80c${number}`,
          date, distanceKm, durationSeconds: 3000,
        },
      }).catch(() => {
        throw new Error('Could not record a synthetic run for annual progression.');
      });
      expect(saved.ok()).toBe(true);
    }

    await page.getByRole('link', { name: 'Profil og indstillinger' }).click();
    await page.getByRole('link', { name: /^Progression/ }).click();
    await expect(title).toBeVisible();
    await expect(tabs.getByRole('link', { name: 'Styrke', exact: true })).toHaveAttribute('aria-current', 'page');
    await expect(year).toContainText(String(currentYear));
    await year.getByRole('button', { name: 'Forrige år' }).click();
    await expect(year).toContainText(String(currentYear - 1));
    await year.getByRole('button', { name: 'Forrige år' }).click();
    await expect(year).toContainText(String(selectedYear));
    await tabs.getByRole('link', { name: 'Løb', exact: true }).click();
    await expect(title).toBeVisible();
    await expect(tabs.getByRole('link', { name: 'Løb', exact: true })).toHaveAttribute('aria-current', 'page');
    await expect(year).toContainText(String(selectedYear));
    await expect(page).toHaveURL(`/progression/loeb?aar=${selectedYear}`);
    await expect(summary.getByText('2', { exact: true })).toBeVisible();
    await expect(summary).toContainText('19,6 km');
    await expectAnnualOverviewLayout(page, year, summary);
    await evidence.screenshot('annual-running-summary');
    if (testInfo.project.name === 'mobile') {
      const viewport = page.viewportSize();
      await page.setViewportSize({ ...viewport, width: 360 });
      await expectAnnualOverviewLayout(page, year, summary);
      await evidence.screenshot('annual-running-summary-360');
      await page.setViewportSize(viewport);
    }
  });

  await evidence.step('Keep the year after switching tabs and handle a year with no runs', async () => {
    await tabs.getByRole('link', { name: 'Styrke', exact: true }).click();
    await expect(page).toHaveURL(`/progression?aar=${selectedYear}`);
    await tabs.getByRole('link', { name: 'Løb', exact: true }).click();
    await year.getByRole('button', { name: 'Næste år' }).click();
    await expect(summary.getByText('1', { exact: true })).toBeVisible();
    await expect(summary).toContainText('10,6 km');

    await page.goto(`/progression/loeb?aar=${currentYear + 1}`);
    await expect(summary.getByText('0', { exact: true })).toBeVisible();
    await expect(summary).toContainText('0 km');
    await expect(page.getByText(`Du har ingen gennemførte løbeture i ${currentYear + 1}.`)).toBeVisible();
    await evidence.screenshot('annual-running-empty');
  });

  await evidence.step('Open the same year overview from the running module', async () => {
    await page.getByRole('navigation', { name: 'Hovednavigation' })
      .getByRole('link', { name: 'Løb', exact: true }).click();
    await expect(page).toHaveURL('/loeb');
    await page.getByRole('link', { name: 'Se løbeprogression' }).click();
    await expect(page).toHaveURL('/progression/loeb');
    await expect(tabs.getByRole('link', { name: 'Løb', exact: true })).toHaveAttribute('aria-current', 'page');
    await expect(year).toContainText(String(currentYear));
  });
});

test('manage personal goals and see the next three weeks on Home', async ({ page, evidence }) => {
  const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
  const dateAfter = days => new Date(Date.parse(today) + days * 86_400_000).toISOString().slice(0, 10);
  const management = page.getByRole('heading', { name: 'Mine mål', exact: true, level: 1 });
  const upcoming = page.getByRole('region', { name: 'Næste træning', exact: true });
  const homeGoals = page.getByRole('region', { name: 'Åbne mål', exact: true });
  const nav = page.getByRole('navigation', { name: 'Hovednavigation' });
  const goalCard = title => page.getByRole('article').filter({ hasText: title });

  async function openGoalsFromProfile() {
    await page.getByRole('link', { name: 'Profil og indstillinger' }).click();
    await page.getByRole('link', { name: /Mine mål/ }).click();
    await expect(management).toBeVisible();
  }

  async function createGoal(title, dueDate, target) {
    await page.getByRole('button', { name: 'Opret mål', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Opret mål' });
    await dialog.getByLabel('Titel').fill(title);
    await dialog.getByLabel('Måldato').fill(dueDate);
    await dialog.getByLabel('Måltal (valgfrit)').fill(target);
    await dialog.getByRole('button', { name: 'Gem mål' }).click();
    await expect(dialog).toBeHidden();
    await expect(goalCard(title)).toBeVisible();
  }

  await evidence.step('Show an empty workout state and preserve the main navigation on Home', async () => {
    const empty = route => route.fulfill({ json: { activity: null } });
    await page.route('**/api/calendar/next', empty, { times: 1 });
    await page.goto('/login');
    const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await expect(upcoming).toContainText('Du har ingen planlagte træninger');
    await expect(homeGoals).toContainText('Du har ingen åbne mål de næste 21 dage.');
    await expect(nav.getByRole('link', { name: 'Hjem' })).toHaveAttribute('aria-current', 'page');
    await expect(nav.getByRole('link')).toHaveCount(5);
    await expect(page.getByRole('region', { name: 'Appens områder' })).toHaveCount(0);
    await expect(upcoming.getByRole('link')).toHaveCount(0);
    await expect(homeGoals.getByRole('link')).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
    await evidence.screenshot('home-no-planned-training');

    const { accessToken } = await (await login).json();
    const headers = { Authorization: `Bearer ${accessToken}` };
    let expectedTraining;
    try {
      const overviewResponse = await page.request.get('/api/running/overview', { headers });
      expect(overviewResponse.ok()).toBe(true);
      const { activePlan } = await overviewResponse.json();
      const data = {
        level: 2, thirtyMinuteDistanceKm: 5, recentWeeklyDistanceKm: 20, recentLongestRunKm: 9,
        targetDistanceKm: 10, targetDate: dateAfter(60), weeklyFrequency: 3,
        selectedDays: [0, 2, 4].map(days => new Date(dateAfter(days)).getUTCDay()),
      };
      const saved = activePlan
        ? await page.request.put(`/api/running/plans/${activePlan.id}`, {
          headers, data: { ...data, version: activePlan.version, replaceActivePlan: true },
        })
        : await page.request.post('/api/running/plans', { headers, data });
      expect(saved.ok()).toBe(true);
      const calendar = await page.request.get(`/api/calendar?from=${today}&to=${dateAfter(6)}`, { headers });
      expect(calendar.ok()).toBe(true);
      const { activities } = await calendar.json();
      expectedTraining = activities.find(activity => activity.state === 0 || activity.state === 1);
    } catch {
      throw new Error('Could not prepare the synthetic training plan for Home.');
    }
    await page.route('**/api/calendar/next', route => route.fulfill({ status: 503 }), { times: 1 });
    await page.reload();
    await expect(upcoming.getByRole('alert')).toBeVisible();
    await upcoming.getByRole('button', { name: 'Prøv træning igen' }).click();
    await expect(upcoming.getByRole('alert')).toHaveCount(0);
    await expect(upcoming.locator('time')).toHaveAttribute('datetime', expectedTraining.date);
    await expect(upcoming.locator('time')).toContainText(/Mandag|Tirsdag|Onsdag|Torsdag|Fredag|Lørdag|Søndag/);
    await expect(upcoming.locator('strong')).toHaveText(expectedTraining.type === 0
      ? /Rolig tur|Lang tur|Tempotur|Intervaller|Måldag/
      : expectedTraining.title);
    await expect(upcoming).toContainText(expectedTraining.type === 0 ? 'Løb' : 'Styrketræning');
    await openGoalsFromProfile();
  });

  await evidence.step('Create an upcoming and a later goal and verify the 21-day boundary on Home', async () => {
    await createGoal('Løb 10 km', dateAfter(21), 'Under 52 minutter');
    await createGoal('Gå en fjeldtur', dateAfter(22), '20 km');
    await page.getByRole('link', { name: 'Tilbage til hjem' }).click();
    await expect(homeGoals).toContainText('Løb 10 km');
    await expect(homeGoals).toContainText('1 åbent mål de næste 21 dage');
    await expect(homeGoals).not.toContainText('Gå en fjeldtur');
    await expect(upcoming.locator('time')).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
    await evidence.screenshot('home-personal-goals');
  });

  await evidence.step('Keep unsaved edits after failure and show saved changes after reload', async () => {
    await openGoalsFromProfile();
    await goalCard('Løb 10 km').getByRole('button', { name: 'Redigér' }).click();
    const edit = page.getByRole('dialog', { name: 'Redigér mål' });
    await edit.getByLabel('Titel').fill('Løb 10 km sammen med en ven');
    await edit.getByLabel('Måldato').fill(dateAfter(14));
    await edit.getByLabel('Måltal (valgfrit)').fill('Under 50 minutter');
    const url = '**/api/goals/*';
    const unavailable = route => route.fulfill({ status: 503 });
    await page.route(url, unavailable, { times: 1 });
    await edit.getByRole('button', { name: 'Gem mål' }).click();
    await expect(edit.getByRole('alert')).toBeVisible();
    await expect(edit.getByLabel('Titel')).toHaveValue('Løb 10 km sammen med en ven');
    await evidence.screenshot('personal-goal-save-retry');
    await edit.getByRole('button', { name: 'Gem mål' }).click();
    await expect(edit).toBeHidden();
    await page.reload();
    const updated = goalCard('Løb 10 km sammen med en ven');
    await expect(updated).toContainText('Under 50 minutter');
    await expect(updated.locator('time')).toHaveAttribute('datetime', dateAfter(14));
    await updated.getByRole('button', { name: 'Markér gennemført' }).click();
    await expect(updated).toContainText('Gennemført');
    await evidence.screenshot('personal-goal-completed');
    await page.getByRole('link', { name: 'Tilbage til hjem' }).click();
    await expect(homeGoals).toContainText('Du har ingen åbne mål de næste 21 dage.');
    await expect(homeGoals).not.toContainText('Løb 10 km sammen med en ven');
  });

  await evidence.step('Cancel deletion once and then remove both synthetic goals', async () => {
    await openGoalsFromProfile();
    for (const title of ['Løb 10 km sammen med en ven', 'Gå en fjeldtur']) {
      const card = goalCard(title);
      await card.getByRole('button', { name: 'Slet', exact: true }).click();
      const remove = page.getByRole('alertdialog', { name: 'Slet mål?' });
      await remove.getByRole('button', { name: 'Behold mål' }).click();
      await expect(card).toBeVisible();
      await card.getByRole('button', { name: 'Slet', exact: true }).click();
      await remove.getByRole('button', { name: 'Slet mål' }).click();
      await expect(card).toHaveCount(0);
    }
    await page.reload();
    await expect(page.getByText('Du har endnu ingen personlige mål.')).toBeVisible();
  });
});

test('see weekly workout counts and today’s nutrition on Home', async ({ page, evidence }, testInfo) => {
  const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
  const weekday = new Date(today).getUTCDay();
  const dayOffset = days => new Date(Date.parse(today) + days * 86_400_000).toISOString().slice(0, 10);
  const monday = dayOffset(-((weekday + 6) % 7));
  const sunday = dayOffset(-((weekday + 6) % 7) - 1);
  const week = page.getByRole('region', { name: 'Ugens træning' });
  const nutrition = page.getByRole('region', { name: 'Dagens kost' });
  const entry = (type, state, date) => ({ id: randomUUID(), title: 'Syntetisk pas', type, state, date });
  let nutritionMode = 'populated';

  async function showNutritionAboveMobileNavigation() {
    const nav = page.getByRole('navigation', { name: 'Hovednavigation' });
    await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
    const lowerEdge = (await nav.boundingBox()).y;
    await expect.poll(async () => {
      const { y, height } = await nutrition.boundingBox();
      return y + height;
    }).toBeLessThanOrEqual(lowerEdge);
  }

  await page.route(/\/api\/calendar\?/, async route => {
    const query = new URL(route.request().url()).searchParams;
    expect(query.get('from')).toBe(monday);
    expect(query.get('to')).toBe(today);
    await route.fulfill({ json: { activities: [
      entry(0, 2, monday),
      entry(0, 2, today),
      entry(1, 2, today),
      entry(1, 0, today),
      entry(1, 1, today),
      entry(0, 2, sunday),
    ] } });
  });
  await page.route(`**/api/nutrition/days/${today}`, async route => {
    if (nutritionMode === 'unavailable') {
      await route.fulfill({ status: 503 });
      return;
    }

    await route.fulfill({ json: {
      date: today,
      totals: { energyKcal: 850, protein: nutritionMode === 'populated' ? 45.5 : null },
      target: nutritionMode === 'populated' ? { energyKcal: 2400, protein: 130 } : null,
      meals: [],
    } });
  });

  await evidence.step('Show four cards with completed workouts and nutrition goals', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(week.getByRole('definition')).toHaveText(['2', '1']);
    await expect(nutrition.getByRole('definition')).toHaveText(['850 af 2400 kcal', '45,5 af 130 g']);
    for (const name of ['Næste træning', 'Åbne mål']) {
      const card = page.getByRole('region', { name });
      await expect(card).toBeVisible();
      await expect(card.getByRole('status')).toHaveCount(0);
    }
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
    if (testInfo.project.name === 'mobile') {
      await showNutritionAboveMobileNavigation();
    }
    await evidence.screenshot('home-four-cards');
  });

  await evidence.step('Retry nutrition independently and show values when no goal is set', async () => {
    nutritionMode = 'unavailable';
    await page.reload();
    await expect(nutrition.getByRole('alert')).toBeVisible();
    await expect(week.getByRole('definition')).toHaveText(['2', '1']);
    nutritionMode = 'no-goals';
    await nutrition.getByRole('button', { name: 'Prøv kost igen' }).click();
    await expect(nutrition.getByRole('definition')).toHaveText(['850 kcal', 'Ukendt']);
    if (testInfo.project.name === 'mobile') {
      await page.setViewportSize({ width: 360, height: 800 });
      await showNutritionAboveMobileNavigation();
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
      await evidence.screenshot('home-nutrition-360');
    }
  });
});

test('GAME-02 collects badges and celebrates saved and imported achievements', async ({ page, request, baseURL, evidence }) => {
  const email = `badge-${randomUUID()}@example.test`;
  const displayName = 'Badge-testbruger';
  const date = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
  const popup = page.getByRole('complementary', { name: 'Badgefejring' });
  const badgeCard = name => page.getByRole('article', { name });
  const category = name => page.getByRole('navigation', { name: 'Badgekategorier' }).getByRole('link', { name, exact: true });
  const claimPath = '/api/badges/celebrations/claim';
  const acknowledgePath = /\/api\/badges\/celebrations\/([0-9a-f-]+)\/acknowledge$/;
  const badgeClaim = () => page.waitForResponse(response => response.ok() &&
    new URL(response.url()).pathname === claimPath);
  const acknowledged = () => page.waitForResponse(response => response.status() === 204 &&
    acknowledgePath.test(new URL(response.url()).pathname));
  let headers;

  await evidence.step('Open the app for the first time with a newly approved badge profile', async () => {
    const sessionHeaders = { Origin: baseURL, 'X-FitnessApp-Session': '1' };
    const register = await request.post('/api/registrations', { data: { displayName, email, password, confirmPassword: password } });
    expect(register.status()).toBe(202);
    const admin = await request.post('/api/auth/login', { headers: sessionHeaders, data: { email: adminEmail, password } });
    expect(admin.status()).toBe(200);
    const { accessToken: adminToken } = await admin.json();
    const adminHeaders = { Authorization: `Bearer ${adminToken}` };
    const pending = await request.get('/api/admin/registrations/pending?limit=100', { headers: adminHeaders });
    expect(pending.status()).toBe(200);
    const { registrations } = await pending.json();
    const registration = registrations.find(item => item.email === email);
    expect(Boolean(registration)).toBe(true);
    const approved = await request.post(`/api/admin/registrations/${registration.id}/approve`, { headers: adminHeaders });
    expect(approved.status()).toBe(204);

    await page.goto('/login');
    const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
    const firstCheck = badgeClaim();
    await submitLogin(page, email);
    await expect(page.getByRole('heading', { name: `Hej, ${displayName}` })).toBeVisible();
    const { accessToken } = await (await login).json();
    headers = { Authorization: `Bearer ${accessToken}` };
    expect((await (await firstCheck).json()).awards).toHaveLength(0);
    await expect(popup).toBeHidden();
  });

  await evidence.step('Finish a saved goal and dismiss its single celebration', async () => {
    await page.goto('/maal');
    await page.getByRole('button', { name: 'Opret mål' }).click();
    const form = page.getByRole('dialog', { name: 'Opret mål' });
    await form.getByLabel('Titel').fill('Min syntetiske milepæl');
    await form.getByLabel('Måldato').fill(date);
    await form.getByRole('button', { name: 'Gem mål' }).click();
    await expect(form).toBeHidden();
    await expect(popup).toBeHidden();

    await page.route(`**${claimPath}`, route => route.fulfill({ status: 503 }), { times: 1 });
    const failed = page.waitForResponse(response => response.status() === 503 && new URL(response.url()).pathname === claimPath);
    const saved = acknowledged();
    await page.getByRole('article').filter({ hasText: 'Min syntetiske milepæl' })
      .getByRole('button', { name: 'Markér gennemført' }).click();
    await failed;
    await expect(popup.getByRole('heading', { name: 'Nyt badge', exact: true })).toBeVisible();
    await expect(popup.getByRole('listitem')).toHaveCount(1);
    await expect(popup).toContainText('Målmester');
    await expect(popup).toContainText('Bronze');
    await expect(popup).toContainText('Du har gennemført dit første mål.');
    await saved;
    await evidence.screenshot('badge-celebration-single');
    await popup.getByRole('button', { name: 'Luk badgefejring' }).click();
    await expect(popup).toBeHidden();
  });

  await evidence.step('Celebrate four badges after closing the training dialog and recover a failed acknowledgement after reload', async () => {
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await page.goto('/loeb/registrer');
    await page.getByLabel('Distance (km)').fill('5,2');
    await page.getByRole('spinbutton', { name: 'Minutter', exact: true }).fill('30');
    await expect(popup).toBeHidden();
    await page.getByRole('button', { name: 'Gem resultat' }).click();
    const reflection = trainingReflection(page);
    await expect(reflection).toBeVisible();
    expect(await page.evaluate(() => window.fitnessBadges.canPresent())).toBe(false);
    await expect(popup).toBeHidden();

    let originalClaim;
    let failedAcknowledgements = 0;
    const failOriginalClaim = async route => {
      const [, claimId] = acknowledgePath.exec(new URL(route.request().url()).pathname);
      originalClaim ??= claimId;
      if (claimId === originalClaim) {
        failedAcknowledgements++;
        await route.fulfill({ status: 503 });
      } else {
        await route.continue();
      }
    };
    await page.route(acknowledgePath, failOriginalClaim);
    const saved = acknowledged();
    await reflection.getByRole('button', { name: 'Spring over' }).click();
    await expect(reflection).toBeHidden();
    await expect(popup.getByRole('heading', { name: 'Nye badges' })).toBeVisible();
    await expect(popup).toHaveCSS('animation-name', 'none');
    await expect(popup.getByRole('listitem')).toHaveCount(4);
    await expect(popup).toContainText('Tur for tur');
    await expect(popup).toContainText('Kilometerjæger');
    await expect(popup.getByRole('listitem').filter({ hasText: 'Distancemærker' })).toHaveCount(2);
    await evidence.screenshot('badge-celebration');
    await expect.poll(() => failedAcknowledgements).toBeGreaterThan(1);
    await page.reload();
    const [, recoveredClaim] = acknowledgePath.exec(new URL((await saved).url()).pathname);
    expect(recoveredClaim).not.toBe(originalClaim);
    await expect(popup).toBeHidden();
    await page.unroute(acknowledgePath, failOriginalClaim);
  });

  async function importRun(distanceKm) {
    const saved = await request.post('/api/running/results/manual', {
      headers, data: { completionId: randomUUID(), date, distanceKm, durationSeconds: 2400 },
    });
    expect(saved.status()).toBe(201);
  }

  await evidence.step('Open the collection from Settings and check all four categories and near-goal progress', async () => {
    for (const distance of [0.6, 0.7, 0.8]) {
      await importRun(distance);
    }

    await page.goto('/indstillinger');
    await page.getByRole('link', { name: /^Badges/ }).click();
    await expect(page).toHaveURL('/indstillinger/badges');
    await expect(category('Løb')).toHaveAttribute('aria-current', 'page');
    const run = badgeCard('Tur for tur');
    await expect(run).toContainText('4 af 5 ture');
    await expect(run).toContainText('Tæt på');
    await expect(run).toContainText('Bronze');
    await expect(run.locator('.badge-medal')).toHaveAttribute('data-tier', '1');
    await expect(run.locator('.badge-medal')).toHaveCSS('background-image', /badge-medals\.png/);
    await expect(badgeCard('Kilometerjæger')).toContainText('7,3 af 25 km');
    await expect(badgeCard('Egen bedste tid')).toContainText('Låst');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
    await evidence.screenshot('badge-collection');

    await run.getByRole('button', { name: 'Tur for tur' }).click();
    const detail = page.getByRole('dialog', { name: 'Tur for tur' });
    await expect(detail.getByRole('listitem')).toHaveCount(6);
    await expect(detail.getByRole('listitem').filter({ hasText: 'Bronze' })).toContainText('Optjent');
    await expect(detail.getByRole('listitem').filter({ hasText: 'Sølv' })).toContainText('Låst');
    await detail.getByRole('button', { name: 'Luk dialog' }).click();
    await category('Styrke').click();
    await expect(badgeCard('Pas for pas')).toContainText('0 af 1 styrkepas');
    await category('Kost').click();
    await expect(badgeCard('Kostdagbog')).toContainText('0 af 1 registreringsdage');
    await category('Mål').click();
    await expect(badgeCard('Målmester')).toContainText('1 af 5 mål');
  });

  await evidence.step('Collect imported rewards on the next app opening without re-celebrating them after reload', async () => {
    await importRun(10);
    await expect(popup).toBeHidden();
    const saved = acknowledged();
    await page.goto('/');
    await expect(popup.getByRole('heading', { name: 'Nye badges' })).toBeVisible();
    await expect(popup.getByRole('listitem')).toHaveCount(2);
    await expect(popup.getByRole('listitem').filter({ hasText: 'Tur for tur' })).toContainText('Sølv');
    await expect(popup.getByRole('listitem').filter({ hasText: 'Distancemærker' })).toContainText('10 km');
    await saved;
    await evidence.screenshot('badge-celebration-next-open');

    const checked = badgeClaim();
    await page.reload();
    expect((await (await checked).json()).awards).toHaveLength(0);
    await expect(popup).toBeHidden();
  });
});

test('earn a running week badge by completing the planned run', async ({ page, evidence }) => {
  const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
  const start = Date.parse(today);
  const targetDate = new Date(start + 110 * 86_400_000).toISOString().slice(0, 10);
  const badge = page.getByRole('article', { name: 'Gennemført løbeplanuge' });
  let headers;
  let plan;

  await evidence.step('Create an isolated running plan and verify the weekly goal', async () => {
    await page.goto('/login');
    const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    const { accessToken } = await (await login).json();
    headers = { Authorization: `Bearer ${accessToken}` };
    try {
      const current = await page.request.get('/api/running/overview', { headers });
      expect(current.ok()).toBe(true);
      const { activePlan } = await current.json();
      const data = {
        level: 2, thirtyMinuteDistanceKm: 5, recentWeeklyDistanceKm: 12, recentLongestRunKm: 5,
        targetDistanceKm: 5, targetDate, weeklyFrequency: 1, selectedDays: [new Date(start).getUTCDay()],
      };
      const saved = activePlan
        ? await page.request.put(`/api/running/plans/${activePlan.id}`, {
          headers, data: { ...data, version: activePlan.version, replaceActivePlan: true },
        })
        : await page.request.post('/api/running/plans', { headers, data });
      expect(saved.ok()).toBe(true);
      plan = await saved.json();
      const manual = await page.request.post('/api/running/results/manual', {
        headers, data: { completionId: randomUUID(), date: today, distanceKm: 5, durationSeconds: 1800 },
      });
      expect(manual.status()).toBe(201);
    } catch {
      throw new Error('Could not prepare the synthetic training and manual result for the running badge.');
    }

    await page.goto('/loeb/milepaele');
    await expect(page).toHaveURL('/indstillinger/badges?kategori=loeb');
    await expect(badge).toContainText('Låst');
    await expect(badge).toContainText('0 af 1 planlagte ture');
    await expect(badge.locator('.badge-medal')).toHaveAttribute('data-tier', '0');
    await evidence.screenshot('running-week-badge-progress');
  });

  await evidence.step('Complete the linked run and see the badge on reload', async () => {
    try {
      const finished = await page.request.post(`/api/running/sessions/${plan.sessions[0].id}/complete`, {
        headers, data: { completionId: randomUUID(), date: today, distanceKm: 4, durationSeconds: 1500 },
      });
      expect(finished.status()).toBe(201);
    } catch {
      throw new Error('Could not complete the synthetic planned run.');
    }
    await page.reload();
    await expect(badge).toContainText('Optjent');
    await expect(badge.locator('.badge-medal')).toHaveAttribute('data-tier', '1');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
    await evidence.screenshot('running-week-badge-earned');
  });

  await evidence.step('Remove the plan and verify the recalculated badge state', async () => {
    try {
      const deleted = await page.request.delete(`/api/running/plans/${plan.id}?version=${plan.version}`, { headers });
      expect(deleted.status()).toBe(204);
    } catch {
      throw new Error('Could not remove the synthetic running plan.');
    }
    await page.reload();
    await expect(badge).toContainText('Låst');
    await expect(badge).toContainText('Ingen planlagte ture i denne uge');
  });
});

test('registration shows that administrator approval is pending', async ({ page, evidence }) => {
  const email = `new-${randomUUID()}@example.test`;
  await evidence.step('Submit a new registration through the login page', async () => {
    await page.goto('/login');
    await page.getByRole('link', { name: 'Opret bruger' }).click();
    await expect(page.getByRole('heading', { name: 'Opret bruger' })).toBeVisible();
    await page.getByLabel('Navn', { exact: true }).fill('Ny testbruger');
    await page.getByLabel('E-mail', { exact: true }).fill(email);
    await fillTestPassword(page.getByLabel('Adgangskode', { exact: true }), password);
    await fillTestPassword(page.getByLabel('Gentag adgangskode', { exact: true }), password);
    await page.getByRole('button', { name: 'Opret bruger' }).click();
  });
  await evidence.step('Confirm that registration was accepted and login requires approval', async () => {
    await expect(page).toHaveURL('/registrering-modtaget');
    await expect(page.getByRole('heading', { name: /Din konto er oprettet|Tak for din registrering/ })).toBeVisible();
    await expect(page.getByText(/administrator/, { exact: false })).toBeVisible();
    await expect(page.getByText(/Du kan logge ind, når kontoen er blevet godkendt/)).toBeVisible();
    await evidence.screenshot('registration-pending');
  });
  await evidence.step('Attempt login before approval', async () => {
    await page.getByRole('link', { name: 'Tilbage til login' }).click();
    await expect(page.getByRole('heading', { name: 'Velkommen tilbage' })).toBeVisible();
    await submitLogin(page, email);
    await expect(page.getByRole('alert')).toHaveText('E-mail eller adgangskode er forkert, eller kontoen har ikke adgang.');
    await expect(page).toHaveURL('/login');
  });
});

test('assess a running goal before saving a realistic date and finish time', async ({ page, evidence }, testInfo) => {
  const next = page.getByRole('button', { name: 'Fortsæt', exact: true });
  let pageErrors = 0;
  page.on('pageerror', () => pageErrors++);

  await evidence.step('Use one question per step and keep current pace separate from the goal', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/loeb/ny');
    await page.getByRole('button', { name: /Helt ny/ }).click();
    await next.click();
    await expect(page.getByRole('button', { name: /Distance på 30 minutter/ })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('button', { name: 'Tilbage', exact: true }).click();
    await page.getByRole('button', { name: /Let øvet/ }).click();
    await next.click();
    await expect(page.getByRole('heading', { name: 'Hvordan vil du angive din løbeform?' })).toBeFocused();
    await expect(page.getByRole('button', { name: /Tid på 5 km/ })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('button', { name: /Det ved jeg ikke/ }).click();
    await next.click();
    await expect(page.getByRole('heading', { name: 'Hvor lang var din længste tur?' })).toBeVisible();
    await page.getByRole('button', { name: 'Tilbage', exact: true }).click();
    await page.getByRole('button', { name: /Tid på 5 km/ }).click();
    await next.click();
    await expect(page.getByRole('heading', { name: 'Hvor hurtigt kan du løbe 5 km?' })).toBeFocused();
    await next.click();
    await expect(page.getByRole('alert')).toContainText('Angiv din tid på 5 km.');
    const fiveKm = page.getByRole('group', { name: 'Tid på 5 km', exact: true });
    await fiveKm.getByLabel('Minutter', { exact: true }).fill('24');
    await expect(page.getByLabel('Længste tur (km)')).toHaveCount(0);
    await expect(page.getByLabel(/Typisk distance pr. uge/)).toHaveCount(0);
    await evidence.screenshot('running-onboarding-5k-time');
    await next.click();
    await page.getByLabel('Længste tur (km)').fill('9');
    await next.click();
    await page.getByRole('button', { name: '10 km', exact: true }).click();
    await expect(page.getByRole('group', { name: 'Ønsket sluttid (valgfrit)' })).toHaveCount(0);
    await next.click();
    await page.getByRole('group', { name: 'Ønsket sluttid (valgfrit)' }).getByLabel('Minutter', { exact: true }).fill('50');
    await next.click();
    for (const day of ['Mandag', 'Onsdag', 'Lørdag']) {
      await page.getByRole('button', { name: day, exact: true }).click();
    }
    await next.click();
    await next.click();
  });

  await evidence.step('Block a short date and give an actionable earliest date', async () => {
    await expect(page.getByText(/Tidligste vurderede måldato er/)).toBeVisible();
    await expect(next).toBeDisabled();
    await page.getByRole('button', { name: 'Måldato', exact: true }).click();
    const calendar = page.getByRole('dialog', { name: 'Vælg måldato' });
    await calendar.locator('.running-date-picker-days button:enabled').first().click();
    await expect(calendar).toBeHidden();
    await expect(page.getByRole('alert')).toContainText('Dit mål kræver mere træningstid.');
    await expect(next).toBeDisabled();
    await evidence.screenshot('running-goal-too-soon');
    if (testInfo.project.use.hasTouch) {
      const viewport = page.viewportSize();
      await page.setViewportSize({ width: 360, height: viewport.height });
      await expect(page.getByRole('alert')).toBeInViewport();
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
      await evidence.screenshot('running-goal-too-soon-360');
      await page.setViewportSize(viewport);
    }
  });

  await evidence.step('Accept a realistic date and persist both the date and finish time', async () => {
    await page.getByRole('button', { name: 'Brug tidligste dato' }).click();
    await expect(page.getByText(/Måldatoen passer til det angivne løbegrundlag/)).toBeVisible();
    await expect(next).toBeEnabled();
    await next.click();
    await expect(page.locator('.running-review').getByText('Måldato', { exact: true })).toBeVisible();
    await expect(page.locator('.running-review').getByText(/^(Mandag|Tirsdag|Onsdag|Torsdag|Fredag|Lørdag|Søndag) \d{1,2}\. [a-z]+ \d{4}$/)).toBeVisible();
    await expect(page.locator('.running-review').getByText('5 km på 24:00', { exact: true })).toBeVisible();
    await expect(page.locator('.running-review').getByText('Ønsket sluttid', { exact: true })).toBeVisible();
    await expect(page.locator('.running-review').getByText('50:00', { exact: true })).toBeVisible();

    const create = page.getByRole('button', { name: 'Opret løbeplan', exact: true });
    if (testInfo.project.use.hasTouch) {
      const createBounds = await create.boundingBox();
      const navBounds = await page.getByRole('navigation', { name: 'Hovednavigation' }).boundingBox();
      expect(createBounds.y + createBounds.height).toBeLessThan(navBounds.y);
    }
    await evidence.screenshot('running-goal-ready');
    await create.click();
    const replace = page.getByRole('alertdialog', { name: 'Erstat aktiv løbeplan?' });
    const plan = page.getByRole('heading', { name: 'Din løbeplan', level: 1 });
    await expect(replace.or(plan)).toBeVisible();
    if (await replace.isVisible()) {
      await replace.getByRole('button', { name: 'Erstat plan', exact: true }).click();
    }
    await expect(page).toHaveURL('/loeb/plan');
    await expect(plan).toBeVisible();
    await expect(page.getByLabel('Planoversigt').getByText('Ønsket sluttid 50:00', { exact: true })).toBeVisible();
    expect(pageErrors).toBe(0);
    await evidence.screenshot('running-goal-persisted');
  });
});

test('save preferred running days and inspect the lighter 50 km goal week', async ({ page, evidence }, testInfo) => {
  const next = page.getByRole('button', { name: 'Fortsæt', exact: true });
  const heading = page.getByRole('heading', { name: 'Din løbeplan', level: 1 });

  await evidence.step('Use the recent training base and choose preferred workout days', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/loeb/ny');
    await page.getByRole('button', { name: /Erfaren/ }).click();
    await next.click();
    await page.getByRole('button', { name: /Distance på 30 minutter/ }).click();
    await next.click();
    await expect(page.getByRole('heading', { name: 'Hvor langt kan du løbe på 30 minutter?' })).toBeFocused();
    await page.getByLabel('Distance på 30 minutter (km)').fill('6,25');
    await expect(page.getByRole('group', { name: 'Tid på 5 km', exact: true })).toHaveCount(0);
    await evidence.screenshot('running-onboarding-30-minute-distance');
    await next.click();
    await page.getByLabel('Længste tur (km)').fill('36');
    await next.click();
    await page.getByLabel(/Anden distance/).fill('50');
    await next.click();
    await next.click();
    for (const day of ['Mandag', 'Onsdag', 'Fredag', 'Søndag']) {
      await page.getByRole('button', { name: day, exact: true }).click();
    }

    await next.click();
    await page.getByRole('button', { name: 'Vælg dage til bestemte ture', exact: true }).click();
    await next.click();
    const shortRun = page.getByRole('combobox', { name: 'Kort, rolig tur' });
    const longRun = page.getByRole('combobox', { name: 'Lang tur' });
    const quality = page.getByRole('combobox', { name: 'Tempo eller intervaller' });
    await shortRun.selectOption('Monday');
    await expect(shortRun).toHaveValue('Monday');
    await expect(longRun).toHaveCount(0);
    await next.click();
    await longRun.selectOption('Sunday');
    await expect(longRun).toHaveValue('Sunday');
    await expect(quality).toHaveCount(0);
    await next.click();
    await quality.selectOption('Wednesday');
    await expect(quality).toHaveValue('Wednesday');
    await expect(quality.locator('option[value="Monday"]')).toBeDisabled();
    await expect(quality.locator('option[value="Sunday"]')).toBeDisabled();
    if (testInfo.project.use.hasTouch) {
      const viewport = page.viewportSize();
      await page.setViewportSize({ width: 360, height: viewport.height });
      await quality.scrollIntoViewIfNeeded();
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
      await evidence.screenshot('run03-weekday-preferences-360');
      await page.setViewportSize(viewport);
    }
    await evidence.screenshot('run03-weekday-preferences');
    await next.click();
  });

  await evidence.step('Save a goal more than a year ahead and inspect the peak run and goal week', async () => {
    await page.getByRole('button', { name: 'Måldato', exact: true }).click();
    const datePicker = page.getByRole('dialog', { name: 'Vælg måldato' });
    await datePicker.getByRole('button', { name: 'Næste år' }).click();
    for (let month = 0; month < 2; month++) {
      await datePicker.getByRole('button', { name: 'Næste måned' }).click();
    }
    await datePicker.locator('.running-date-picker-day:not(.is-outside-month):enabled')
      .and(datePicker.getByRole('button', { name: /^Onsdag / })).first().click();
    await expect(next).toBeEnabled();
    await expect(page.getByText('Vælg en dato op til to år frem.', { exact: false })).toBeVisible();
    await evidence.screenshot('run03-goal-date-beyond-one-year');
    await next.click();
    const review = page.locator('.running-review');
    await expect(review.locator('.running-review-row').filter({ hasText: 'Lang tur' })).toContainText('Søndag');
    await expect(review.locator('.running-review-row').filter({ hasText: 'Tempo eller intervaller' })).toContainText('Onsdag');
    const { sessions, targetDate, recentWeeklyDistanceKm, weeklyFrequency, thirtyMinuteDistanceKm } = await saveRunningPlan(page, heading);
    expect(recentWeeklyDistanceKm).toBeNull();
    expect(weeklyFrequency).toBe(4);
    expect(thirtyMinuteDistanceKm).toBe(6.25);
    const firstTrainingDate = sessions[0].date;
    expect((Date.parse(targetDate) - Date.parse(firstTrainingDate)) / 86_400_000).toBeGreaterThan(365);
    const peak = sessions.find(session => session.plannedDistanceKm === 40);
    expect(peak).toBeDefined();
    expect(peak.plannedDistanceKm * peak.paceMaxSecondsPerKm).toBeLessThanOrEqual(4 * 60 * 60);
    const daysToGoal = (Date.parse(targetDate) - Date.parse(peak.date)) / 86_400_000;
    expect(daysToGoal).toBeGreaterThan(14);
    expect(daysToGoal).toBeLessThanOrEqual(28);
    await page.goto(`/loeb/plan/${peak.id}`);
    await expect(page.getByRole('heading', { name: 'Lang tur', exact: true })).toBeVisible();
    await expect(page.getByText('40 km', { exact: true })).toBeVisible();
    await evidence.screenshot('run03-extended-long-run');
    await page.getByRole('link', { name: 'Tilbage til planen' }).click();
    await page.getByRole('button', { name: 'Se målugen' }).click();
    const goal = page.getByRole('link', { name: /Måldag.*50 km/ });
    await expect(goal).toHaveCount(1);
    await expect(goal).toBeVisible();
    await expect(page.getByText(/Træning i ugen .*km/)).toBeVisible();
    await expect(page.getByRole('link', { name: /Lang tur/ })).toHaveCount(0);
    await goal.scrollIntoViewIfNeeded();
    await evidence.screenshot('run03-goal-week');

    const easy = page.getByRole('link', { name: /Rolig tur.*km/ }).first();
    if (await easy.count() === 0) {
      await page.getByRole('button', { name: 'Forrige uge' }).click();
    }

    await easy.click();
    await expect(page.getByText('Nedtrapning', { exact: true })).toBeVisible();
    await expect(page.getByText(/Løb kort og roligt i samtaletempo/)).toBeVisible();
    await evidence.screenshot('run03-taper-detail');
  });
});

test('train beyond race distance and inspect specific intervals in an established 10 km plan', async ({ page, evidence }) => {
  const next = page.getByRole('button', { name: 'Fortsæt', exact: true });
  const planHeading = page.getByRole('heading', { name: 'Din løbeplan', level: 1 });

  await evidence.step('Create an established 10 km plan with four weekly running days', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/loeb/ny');
    await page.getByRole('button', { name: /Erfaren/ }).click();
    await next.click();
    await next.click();
    await page.getByRole('group', { name: 'Tid på 5 km', exact: true }).getByLabel('Minutter', { exact: true }).fill('24');
    await next.click();
    await page.getByLabel('Længste tur (km)').fill('13');
    await next.click();
    await page.getByRole('button', { name: '10 km', exact: true }).click();
    await next.click();
    await next.click();
    for (const day of ['Mandag', 'Onsdag', 'Fredag', 'Søndag']) {
      await page.getByRole('button', { name: day, exact: true }).click();
    }
    await next.click();
    await next.click();

    await page.getByRole('button', { name: 'Måldato', exact: true }).click();
    const calendar = page.getByRole('dialog', { name: 'Vælg måldato' });
    await calendar.getByRole('button', { name: 'Næste måned' }).click();
    await calendar.getByRole('button', { name: 'Næste måned' }).click();
    await calendar.getByRole('button', { name: 'Næste måned' }).click();
    await calendar.locator('.running-date-picker-day:not(.is-outside-month):enabled').first().click();
    await expect(next).toBeEnabled();
    await next.click();
  });

  await evidence.step('Verify a long run beyond 10 km, two-minute repeats and the separate goal', async () => {
    const { sessions, targetDate, recentResultDistanceKm, recentResultDurationSeconds } = await saveRunningPlan(page, planHeading);
    const peak = sessions.find(session => session.structure.startsWith('Lang tur:') && session.plannedDistanceKm > 10);
    const intervals = sessions.find(session => session.structure.includes('Arbejdsintervaller'));
    expect(recentResultDistanceKm).toBe(5);
    expect(recentResultDurationSeconds).toBe(1440);
    expect(peak).toBeDefined();
    expect(intervals).toBeDefined();
    expect((Date.parse(targetDate) - Date.parse(peak.date)) / 86_400_000).toBeGreaterThan(7);

    await page.goto(`/loeb/plan/${peak.id}`);
    await expect(page.getByRole('heading', { name: 'Lang tur', exact: true })).toBeVisible();
    const displayedDistance = new Intl.NumberFormat('da-DK', { maximumFractionDigits: 1 }).format(peak.plannedDistanceKm);
    await expect(page.getByText(`${displayedDistance} km`, { exact: true })).toBeVisible();
    await evidence.screenshot('run03-established-10k-long-run');

    await page.goto(`/loeb/plan/${intervals.id}`);
    await expect(page.getByRole('heading', { name: 'Intervaller', exact: true })).toBeVisible();
    await expect(page.getByText('Tempo i intervallerne', { exact: true })).toBeVisible();
    await expect(page.getByText(/× 2 min hurtigt, men kontrolleret/)).toBeVisible();
    await expect(page.getByText('Nedjog', { exact: true })).toBeVisible();
    await evidence.screenshot('run03-established-10k-intervals');

    await page.getByRole('link', { name: 'Tilbage til planen' }).click();
    await page.getByRole('button', { name: 'Se målugen' }).click();
    await expect(page.getByRole('link', { name: /Måldag.*10 km/ })).toHaveCount(1);
    await expect(page.getByRole('link', { name: /Intervaller|Lang tur/ })).toHaveCount(0);
  });
});

test('delete a running plan and keep the result in history', async ({ page, evidence }, testInfo) => {
  const dialog = page.getByRole('alertdialog', { name: 'Slet løbeplan?' });
  const openDelete = page.getByRole('button', { name: 'Slet løbeplan', exact: true });
  const confirmDelete = dialog.getByRole('button', { name: 'Slet løbeplan', exact: true });
  const plannedRunning = page.getByRole('button', { name: /^Åbn muligheder for Løb.*Planlagt/i });
  const calendarFor = date => `/kalender?maaned=${date.slice(0, 7)}&dato=${date}`;
  const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen', year: 'numeric',
    month: '2-digit', day: '2-digit' }).format(new Date());
  const dateAfter = days => new Date(Date.parse(today) + days * 86_400_000).toISOString().slice(0, 10);
  let plannedDay;
  let resultId;

  await evidence.step('Create an isolated synthetic plan with a finished run and a planned run', async () => {
    await page.goto('/login');
    const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    const { accessToken } = await (await login).json();
    const headers = { Authorization: `Bearer ${accessToken}` };
    const overview = await page.request.get('/api/running/overview', { headers });
    expect(overview.ok()).toBe(true);
    const { activePlan } = await overview.json();
    const data = {
      level: 2, thirtyMinuteDistanceKm: 5, recentWeeklyDistanceKm: 20, recentLongestRunKm: 9,
      targetDistanceKm: 10, targetDate: dateAfter(90), weeklyFrequency: 3,
      selectedDays: [0, 2, 4].map(days => new Date(dateAfter(days)).getUTCDay()),
    };
    const saved = activePlan
      ? await page.request.put(`/api/running/plans/${activePlan.id}`, {
        headers, data: { ...data, version: activePlan.version, replaceActivePlan: true },
      })
      : await page.request.post('/api/running/plans', { headers, data });
    expect(saved.ok()).toBe(true);
    const { sessions } = await saved.json();
    expect(sessions[0].date).toBe(today);
    plannedDay = sessions[1].date;
    const completed = await page.request.post(`/api/running/sessions/${sessions[0].id}/complete`, {
      headers, data: { completionId: randomUUID(), date: today, distanceKm: 5.2, durationSeconds: 1800,
        note: 'Syntetisk testtur til løbehistorikken' },
    });
    expect(completed.status()).toBe(201);
    resultId = (await completed.json()).id;

    await page.goto(calendarFor(plannedDay));
    await expect(plannedRunning).toBeVisible();
  });

  await evidence.step('Cancel once, recover from a server error, and confirm deletion', async () => {
    await page.goto('/loeb/plan');
    await openDelete.click();
    await expect(dialog).toContainText('Gennemførte løb bliver i historikken.');
    await expect(dialog.getByRole('button', { name: 'Annuller', exact: true })).toBeFocused();
    await evidence.screenshot('run04-confirm-delete');
    if (testInfo.project.use.hasTouch) {
      const viewport = page.viewportSize();
      await page.setViewportSize({ width: 360, height: viewport.height });
      const bounds = await confirmDelete.boundingBox();
      expect(bounds.x).toBeGreaterThanOrEqual(0);
      expect(bounds.x + bounds.width).toBeLessThanOrEqual(360);
      await evidence.screenshot('run04-confirm-delete-360');
      await page.setViewportSize(viewport);
    }
    await dialog.getByRole('button', { name: 'Annuller', exact: true }).click();
    await expect(dialog).toBeHidden();
    await expect(page.getByRole('region', { name: 'Planoversigt' })).toBeVisible();

    await page.route('**/api/running/plans/*?version=*', route => route.fulfill({ status: 503 }), { times: 1 });
    await openDelete.click();
    await confirmDelete.click();
    await expect(dialog.getByRole('alert')).toContainText('Prøv igen');
    await expect(confirmDelete).toBeEnabled();
    await evidence.screenshot('run04-recoverable-error');
    await confirmDelete.click();
    await expect(dialog).toBeHidden();
    await expect(page.getByRole('heading', { name: 'Ingen aktiv plan' })).toBeVisible();
    await expect(page.getByRole('status')).toContainText('Løbeplanen er slettet.');
    await evidence.screenshot('run04-plan-deleted');
  });

  await evidence.step('Verify the future calendar entry is gone and the completed run still has its details', async () => {
    await page.goto(calendarFor(plannedDay));
    await expect(page.locator('.calendar-week-grid')).toBeVisible();
    await expect(plannedRunning).toHaveCount(0);
    await evidence.screenshot('run04-calendar-cleared');

    await page.goto('/loeb/resultater');
    const result = page.locator(`a[href="/loeb/resultater/${resultId}"]`);
    await expect(result).toContainText('5,2 km');
    await result.click();
    await expect(page.getByRole('region', { name: 'Planlagt løb' })).toBeVisible();
    await expect(page.getByRole('region', { name: 'Faktisk resultat' })).toContainText('Syntetisk testtur til løbehistorikken');
    await evidence.screenshot('run04-result-preserved');
  });
});

test('strength navigation and browser history', async ({ page, evidence }, testInfo) => {
  const home = page.getByRole('heading', { name: 'Hej, Testadministrator' });
  const nav = page.getByRole('navigation', { name: 'Hovednavigation' });
  const mobile = testInfo.project.use.hasTouch;
  const tab = (name) => nav.getByRole('link', { name, exact: true });
  const selectTab = (name) => mobile ? tab(name).tap() : tab(name).click();
  const expectActiveTab = async (name) => {
    await expect(tab(name)).toHaveAttribute('aria-current', 'page');
    await expect(nav.locator('[aria-current="page"]')).toHaveCount(1);
  };
  let pageErrors = 0;
  page.on('pageerror', () => pageErrors++);

  await evidence.step('Sign in and open strength from the main navigation', async () => {
    await page.goto('/login');
    await expect(page.getByRole('heading', { name: 'Velkommen tilbage' })).toBeVisible();
    await expect(nav).toHaveCount(0);
    await submitLogin(page, adminEmail);
    await expect(home).toBeVisible();
    await selectTab('Træning');
    await expectStrength(page);
    await expectActiveTab('Træning');
  });
  await evidence.step('Show only the navigation for the current viewport', async () => {
    await expect(nav).toHaveCount(1);
    await expect(nav).toBeInViewport({ ratio: 1 });
    if (mobile) {
      await expect(nav).toHaveClass('strength-bottom-nav');
      await expect(nav).toHaveCSS('bottom', '0px');
      const bottom = await nav.evaluate((element) => element.getBoundingClientRect().bottom);
      expect(bottom).toBeCloseTo(page.viewportSize().height, 0);
    } else {
      await expect(nav).toHaveClass('app-desktop-nav');
      const header = page.getByRole('banner').filter({ has: nav });
      await expect(header).toHaveCSS('position', 'sticky');
      const top = () => header.evaluate((element) => element.getBoundingClientRect().top);
      expect(await top()).toBeCloseTo(0, 0);
      await page.evaluate(() => window.scrollTo(0, 100));
      await expect.poll(() => page.evaluate(() => window.scrollY)).toBeGreaterThan(0);
      expect(await top()).toBeCloseTo(0, 0);
      await page.evaluate(() => window.scrollTo(0, 0));
    }
    await evidence.screenshot('strength');
  });
  await evidence.step('Open every other training-area tab from strength', async () => {
    for (const [name, route] of [['Kost', '/kost'], ['Løb', '/loeb'], ['Kalender', '/kalender']]) {
      await selectTab(name);
      await expect(page).toHaveURL(route);
      await expect(page.getByRole('heading', { name, exact: true, level: 1 })).toBeVisible();
      await expectActiveTab(name);
      await selectTab('Træning');
      await expectStrength(page);
      await expectActiveTab('Træning');
    }
  });
  await evidence.step('Return home with the main navigation and verify browser history', async () => {
    await selectTab('Hjem');
    await expect(page).toHaveURL('/');
    await expect(home).toBeVisible();
    await expectActiveTab('Hjem');
    await evidence.screenshot('home-after-navigation');

    await page.goBack();
    await expectStrength(page);
    await expectActiveTab('Træning');
    await page.goForward();
    await expect(page).toHaveURL('/');
    await expect(home).toBeVisible();
    await expectActiveTab('Hjem');
  });
  await evidence.step('Open a protected deep link and use the keyboard navigation', async () => {
    await page.goto('/loeb/resultater');
    await expect(page.getByRole('heading', { name: 'Resultathistorik', level: 1 })).toBeVisible();
    await expectActiveTab('Løb');
    await tab('Kost').focus();
    await page.keyboard.press('Shift+Tab');
    await expect(tab('Hjem')).toBeFocused();
    await expect(tab('Hjem')).toHaveCSS('outline-style', 'solid');
    await expect(tab('Hjem')).toHaveCSS('outline-width', '2px');
    await evidence.screenshot('keyboard-focus');
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL('/');
    await expect(home).toBeVisible();
    await expectActiveTab('Hjem');
  });
  if (mobile) {
    await evidence.step('Keep the navigation visible on a 360px phone', async () => {
      await page.setViewportSize({ width: 360, height: 800 });
      await selectTab('Træning');
      await expectStrength(page);
      await expectActiveTab('Træning');
      await expect(nav).toBeInViewport({ ratio: 1 });
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
      await evidence.screenshot('strength-360');
    });
  }
  expect(pageErrors).toBe(0);
});

test('earn a nutrition badge by logging food on consecutive days', async ({ page, evidence }) => {
  const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
  const dateAgo = days => new Date(Date.parse(today) - days * 86_400_000).toISOString().slice(0, 10);
  const badge = page.getByRole('article', { name: 'På stribe' });
  const ids = [];
  await page.goto('/login');
  const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
  await submitLogin(page, adminEmail);
  await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
  const { accessToken } = await (await login).json();
  const headers = { Authorization: `Bearer ${accessToken}` };

  async function logFood(date) {
    const id = randomUUID();
    try {
      const response = await page.request.post('/api/nutrition/entries', {
        headers, data: { id, date, mealSlot: 0, foodId: 900001, grams: 100 },
      });
      expect(response.status()).toBe(201);
      ids.push(id);
    } catch {
      throw new Error('Could not save a synthetic food entry.');
    }
  }

  try {
    await evidence.step('Open the nutrition badge and see two qualifying days', async () => {
      await logFood(dateAgo(3));
      await logFood(dateAgo(2));
      await page.goto('/kost/milepaele');
      await expect(page).toHaveURL('/indstillinger/badges?kategori=kost');
      await expect(badge).toContainText('Låst');
      await expect(badge).toContainText('2 af 3 kostdage i træk');
      await expect(badge.locator('.badge-medal')).toHaveAttribute('data-tier', '0');
      await evidence.screenshot('nutrition-streak-progress');
    });

    await evidence.step('Complete the three-day streak and verify the badge after reload', async () => {
      await logFood(dateAgo(1));
      await page.reload();
      await expect(badge).toContainText('Bronze');
      await expect(badge).toContainText('3 af 7 kostdage i træk');
      await expect(badge.locator('.badge-medal')).toHaveAttribute('data-tier', '1');
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize().width);
      await evidence.screenshot('nutrition-streak-earned');
    });
  } finally {
    for (const id of ids) {
      try {
        const response = await page.request.delete(`/api/nutrition/entries/${id}`, { headers });
        expect(response.ok()).toBe(true);
      } catch {
        throw new Error('Could not remove a synthetic food entry.');
      }
    }
  }
});

test('show ingredient nutrients for grams and recipe portions', async ({ page, evidence }, testInfo) => {
  const overview = page.getByRole('region', { name: 'Makronæringsstoffer' });
  const carbohydrates = overview.locator('.nutrition-macro.carbohydrate');
  const meal = page.locator('.nutrition-meal.is-open');
  const foodDialog = page.getByRole('dialog', { name: 'Tilføj mad' });
  const recipeName = 'Testmorgenmad ' + testInfo.project.name;
  const month = testInfo.project.name === 'desktop' ? '01' : '02';
  const date = '2025-' + month + '-15';
  const portionDate = '2025-' + month + '-16';
  const route = (day) => '/kost?dato=' + day + '&maaltid=Breakfast';
  const gryn = () => meal.getByRole('article', { name: 'Testgryn', exact: true });
  const fruit = () => meal.getByRole('article', { name: 'Testfrugt', exact: true });

  async function expectNutrients(scope, values) {
    const nutrients = scope.locator('dl.nutrition-ingredient-nutrients');
    await expect(nutrients.locator('dt')).toHaveText(['kcal', 'Prot.', 'Kulh.', 'Fedt', 'Sukker']);
    await expect(nutrients.getByTitle('Kalorier', { exact: true })).toHaveText('kcal');
    await expect(nutrients.getByTitle('Protein', { exact: true })).toHaveText('Prot.');
    await expect(nutrients.getByTitle('Kulhydrater', { exact: true })).toHaveText('Kulh.');
    await expect(nutrients.locator('dd')).toHaveText(values);
  }

  async function expectSingleNutrientRow(scope) {
    const layout = await scope.locator('dl.nutrition-ingredient-nutrients').evaluate((list) => {
      const tops = new Set(Array.from(list.children, (item) => item.getBoundingClientRect().top));
      const labelsAndValues = Array.from(list.querySelectorAll('dt, dd'));
      return {
        rows: tops.size,
        overflow: labelsAndValues.some((item) => item.scrollWidth > item.clientWidth + 1),
        wrapped: labelsAndValues.filter((item) => {
          const text = document.createRange();
          text.selectNodeContents(item.querySelector('abbr') ?? item);
          return text.getClientRects().length > 1;
        }).map((item) => item.textContent.trim()),
      };
    });
    expect(layout).toEqual({ rows: 1, overflow: false, wrapped: [] });
  }

  async function openIngredient(name) {
    await meal.getByRole('button', { name: /Tilføj mad$/ }).click();
    await foodDialog.getByRole('textbox', { name: 'Søg efter madvare' }).fill(name);
    await foodDialog.getByRole('button', { name: new RegExp(name) }).click();
    await expect(foodDialog.getByRole('heading', { name, exact: true })).toBeVisible();
  }

  await evidence.step('Show the carbohydrate target on a day without entries', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/indstillinger/ernaeringsmaal');
    await page.getByLabel('Kulhydrat', { exact: true }).fill('180');
    await page.getByRole('button', { name: 'Gem mål' }).click();
    await expect(page).toHaveURL('/kost');
    await page.goto(route(date));
    await expect(carbohydrates).toContainText('0 g af 180 g');
    await expect(meal.getByText('Ingen mad registreret endnu.')).toBeVisible();
    await evidence.screenshot('nutrition-carbohydrates-empty');
  });

  await evidence.step('Preview and save the exact nutrient amounts for 250 grams', async () => {
    await openIngredient('Testgryn');
    const amount = foodDialog.getByLabel('Mængde', { exact: true });
    const add = foodDialog.getByRole('button', { name: 'Tilføj til morgenmad' });
    await amount.fill('0');
    await expect(foodDialog.getByRole('alert')).toBeVisible();
    await expect(add).toBeDisabled();
    await amount.fill('250');
    await expect(foodDialog.getByText('Næringsindhold for 250 g')).toBeVisible();
    await expectNutrients(foodDialog, ['305,7', '21,1', '55,7', '3,1', '8,2']);
    await expectSingleNutrientRow(foodDialog);
    await evidence.screenshot('nutrition-quantity-macros');
    if (testInfo.project.use.hasTouch) {
      const viewport = page.viewportSize();
      await page.setViewportSize({ ...viewport, width: 360 });
      await expectSingleNutrientRow(foodDialog);
      await evidence.screenshot('nutrition-quantity-macros-360');
      await page.setViewportSize(viewport);
    }
    await add.click();
    await expect(foodDialog).toBeHidden();
    await expectNutrients(gryn(), ['305,7', '21,1', '55,7', '3,1', '8,2']);
    await expect(carbohydrates).toContainText('55,7 g af 180 g');
    await expect(carbohydrates.getByRole('progressbar')).toHaveAttribute('aria-valuenow', /^55\.70*$/);
  });

  await evidence.step('Keep unknown sugar and known zero distinct and reload edited values', async () => {
    await openIngredient('Testfrugt');
    await expectNutrients(foodDialog, ['52', '0', '14', '0,2', 'Ukendt']);
    await foodDialog.getByRole('button', { name: 'Tilføj til morgenmad' }).click();
    await expect(foodDialog).toBeHidden();
    await expectNutrients(fruit(), ['52', '0', '14', '0,2', 'Ukendt']);
    await gryn().getByRole('button', { name: 'Forøg Testgryn' }).click();
    await expect(gryn().getByText('260 g', { exact: true })).toBeVisible();
    await page.reload();
    await expectNutrients(gryn(), ['317,9', '21,9', '57,9', '3,2', '8,5']);
    await expectNutrients(fruit(), ['52', '0', '14', '0,2', 'Ukendt']);
    await expect(carbohydrates).toContainText('71,9 g af 180 g');
    await expect(overview.locator('.nutrition-macro.sugar')).toContainText('Ukendt');
    await expectSingleNutrientRow(gryn());
    await expectSingleNutrientRow(fruit());
    await meal.evaluate((element) => element.scrollIntoView({ block: 'center' }));
    await evidence.screenshot('nutrition-logged-ingredient-macros');
    if (testInfo.project.use.hasTouch) {
      const viewport = page.viewportSize();
      await page.setViewportSize({ ...viewport, width: 360 });
      await expectSingleNutrientRow(gryn());
      await expectSingleNutrientRow(fruit());
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
      await meal.evaluate((element) => element.scrollIntoView({ block: 'center' }));
      await evidence.screenshot('nutrition-logged-ingredient-macros-360');
      await page.setViewportSize(viewport);
    }
  });

  await evidence.step('Add half a saved meal and display each ingredient at its adjusted amount', async () => {
    await meal.getByRole('button', { name: 'Gem som måltid' }).click();
    const saveDialog = page.getByRole('dialog', { name: 'Gem som måltid' });
    await saveDialog.getByLabel('Navn', { exact: true }).fill(recipeName);
    await saveDialog.getByRole('button', { name: 'Gem måltid' }).click();
    await expect(saveDialog).toBeHidden();
    await page.goto(route(portionDate));
    await expect(meal.getByText('Ingen mad registreret endnu.')).toBeVisible();
    await meal.getByRole('button', { name: /Tilføj måltid$/ }).click();
    const portions = page.getByRole('dialog', { name: 'Tilføj måltid' });
    await portions.getByRole('button', { name: new RegExp('^' + recipeName + ' ') }).click();
    await portions.getByLabel('Portioner', { exact: true }).fill('0,5');
    await portions.getByRole('button', { name: 'Tilføj til morgenmad' }).click();
    await expect(portions).toBeHidden();
    await expect(gryn().getByText('130 g', { exact: true })).toBeVisible();
    await expectNutrients(gryn(), ['158,9', '11', '29', '1,6', '4,2']);
    await expect(fruit().getByText('50 g', { exact: true })).toBeVisible();
    await expectNutrients(fruit(), ['26', '0', '7', '0,1', 'Ukendt']);
    await expect(carbohydrates).toContainText('36 g af 180 g');
    await meal.evaluate((element) => element.scrollIntoView({ block: 'center' }));
    await evidence.screenshot('nutrition-portion-macros');
  });
});

test('edit and finish a strength workout with a post-workout reflection', async ({ page, evidence }, testInfo) => {
  const programName = `Playwright styrke ${testInfo.project.name}`;
  const workoutName = `Styrkepas ${testInfo.project.name}`;
  const exerciseList = page.locator('.strength-exercise-rows');
  const names = ['Squat', 'Roning', 'Step-up', 'Bænkpres', 'Dødløft'];
  const note = '1 minut pause mellem sæt';
  const editedNote = '2 minutters pause mellem sæt';
  const addedNote = 'Roligt tempo i sidste sæt <test>';
  const clearedNote = 'Vent på ledig bænk';
  const finish = page.getByRole('button', { name: 'Gem og afslut træning' });
  let pageErrors = 0;
  page.on('pageerror', () => pageErrors++);
  const expectOrder = (order) => expect(exerciseList.locator('.strength-exercise-card-title'))
    .toHaveText(order.map((name, index) => `${index + 1}. ${name}`));

  await evidence.step('Create a workout and verify large set and rep buttons', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/styrke/opret');
    await page.getByLabel('Navn på program').fill(programName);
    await page.getByRole('button', { name: 'Opret program', exact: true }).click();
    await expect(page.getByRole('heading', { name: programName })).toBeVisible();
    await page.getByRole('link', { name: /Tilføj træning/ }).click();
    await page.getByLabel('Navn på træning').fill(workoutName);
    for (const name of names) {
      await page.getByRole('button', { name: 'Vælg øvelse', exact: true }).click();
      const picker = page.getByRole('dialog', { name: 'Vælg øvelse' });
      await picker.getByRole('button', { name: 'Øvelsen findes ikke? Opret selv' }).click();
      const dialog = page.getByRole('dialog', { name: 'Tilføj øvelse' });
      await expect(dialog.getByLabel('Navn på øvelse')).toBeFocused();
      await dialog.getByLabel('Navn på øvelse').fill(name);
      if (name === 'Squat') {
        await evidence.screenshot('strength-catalog-manual-form');
        for (const label of ['Færre sæt', 'Flere sæt', 'Færre gentagelser', 'Flere gentagelser']) {
          const bounds = await dialog.getByRole('button', { name: label, exact: true }).boundingBox();
          expect(bounds?.width).toBeGreaterThanOrEqual(44);
          expect(bounds?.height).toBeGreaterThanOrEqual(44);
        }
        await dialog.getByRole('button', { name: 'Flere sæt' }).click();
        await dialog.getByRole('button', { name: 'Færre gentagelser' }).click();
        await expect(dialog.getByRole('spinbutton', { name: 'Sæt' })).toHaveValue('4');
        await expect(dialog.getByRole('spinbutton', { name: 'Gentagelser' })).toHaveValue('9');
        await dialog.getByLabel('Note (valgfri)').fill(note);
        await evidence.screenshot('strength-exercise-controls');
      }
      if (name === 'Bænkpres') {
        await dialog.getByLabel('Note (valgfri)').fill(clearedNote);
      }
      await dialog.getByRole('button', { name: 'Gem øvelse' }).click();
      await expect(dialog).toBeHidden();
    }
    await expectOrder(names);
  });

  await evidence.step('Drag an exercise and reorder with the keyboard, then reload the saved workout', async () => {
    const squat = exerciseList.getByRole('button', { name: 'Flyt Squat', exact: true });
    const roning = exerciseList.getByRole('button', { name: 'Flyt Roning', exact: true });
    await squat.scrollIntoViewIfNeeded();
    const source = await squat.boundingBox();
    const target = await roning.boundingBox();
    const from = { x: Math.round(source.x + source.width / 2), y: Math.round(source.y + source.height / 2) };
    const to = { x: Math.round(target.x + target.width / 2), y: Math.round(target.y + target.height / 2) };
    if (testInfo.project.use.hasTouch) {
      const cdp = await page.context().newCDPSession(page);
      try {
        await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [from] });
        await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [to] });
        await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
      } finally {
        await cdp.detach();
      }
    } else {
      await page.mouse.move(from.x, from.y);
      await page.mouse.down();
      await page.mouse.move(to.x, to.y, { steps: 6 });
      await page.mouse.up();
    }
    await expectOrder(['Roning', 'Squat', ...names.slice(2)]);
    await squat.press('ArrowDown');
    const reordered = ['Roning', 'Step-up', 'Squat', ...names.slice(3)];
    await expectOrder(reordered);
    await expect(squat).toBeFocused();
    await evidence.screenshot('strength-reordered');

    const editSquat = exerciseList.getByRole('button', { name: 'Rediger øvelsen Squat', exact: true });
    await editSquat.press('Enter');
    const dialog = page.getByRole('dialog', { name: 'Rediger øvelse' });
    await dialog.getByRole('button', { name: 'Vælg fra katalog' }).click();
    const picker = page.getByRole('dialog', { name: 'Vælg øvelse' });
    await expect(picker.getByRole('searchbox')).toBeFocused();
    await picker.getByRole('button', { name: 'Tilbage til øvelsen' }).click();
    await expect(dialog.getByLabel('Navn på øvelse')).toHaveValue('Squat');
    await expect(dialog.getByLabel('Note (valgfri)')).toHaveValue(note);
    await dialog.getByRole('button', { name: 'Flere sæt', exact: true }).click();
    await dialog.getByRole('button', { name: 'Gem øvelse', exact: true }).press('Enter');
    await expect(dialog).toBeHidden();
    await expect(editSquat).toBeFocused();
    await expect(editSquat.getByText(/5 sæt/)).toBeVisible();
    await evidence.screenshot('strength-edit-focus-restored');

    await page.getByRole('button', { name: 'Gem træning', exact: true }).click();
    await page.getByRole('link', { name: 'Rediger', exact: true }).click();
    await expectOrder(reordered);
    await page.getByRole('button', { name: 'Tilbage til program' }).click();
  });

  await evidence.step('Edit, add and clear comments in the active workout', async () => {
    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
    const squat = page.locator('.strength-active-card').filter({ hasText: 'Squat' });
    const edit = squat.getByRole('button', { name: note, exact: true });
    const squatComment = page.getByRole('dialog', { name: 'Kommentar til Squat' });
    await expect(squat.locator(':scope > :last-child')).toHaveText(note);
    await edit.scrollIntoViewIfNeeded();
    await evidence.screenshot('strength-active-note');
    if (testInfo.project.use.hasTouch) {
      await edit.tap();
    } else {
      await edit.press('Enter');
    }
    const comment = squatComment.getByLabel('Kommentar', { exact: true });
    await expect(comment).toHaveValue(note);
    await expect(comment).toHaveAttribute('maxlength', '250');
    await expect(comment).toBeFocused();
    await expect(squatComment.getByRole('button')).toHaveCount(2);
    await comment.fill('Ændring der annulleres');
    const closeComment = squatComment.getByRole('button', { name: 'Luk dialog', exact: true });
    if (testInfo.project.use.hasTouch) {
      await closeComment.tap();
    } else {
      await closeComment.press('Enter');
    }
    await expect(squatComment).toBeHidden();
    await expect(edit).toBeVisible();
    if (!testInfo.project.use.hasTouch) {
      await expect(edit).toBeFocused();
    }
    await edit.click();
    await expect(comment).toHaveValue(note);
    await comment.fill(editedNote);
    await expect(comment).toHaveValue(editedNote);
    await expect(squatComment.getByText('Gælder kun denne træning.')).toBeVisible();
    await evidence.screenshot('strength-active-comment-edit');
    if (testInfo.project.use.hasTouch) {
      const standardViewport = page.viewportSize();
      await page.setViewportSize({ width: 360, height: standardViewport.height });
      await expect(squatComment).toBeInViewport({ ratio: 1 });
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
      await evidence.screenshot('strength-active-comment-360');
      await page.setViewportSize(standardViewport);
    }

    await squatComment.getByRole('button', { name: 'Gem kommentar', exact: true }).click();
    await expect(squatComment).toBeHidden();
    await expect(squat.getByRole('button', { name: editedNote, exact: true })).toBeVisible();
    const bench = page.locator('.strength-active-card').filter({ hasText: 'Bænkpres' });
    const benchComment = page.getByRole('dialog', { name: 'Kommentar til Bænkpres' });
    await bench.getByRole('button', { name: clearedNote, exact: true }).click();
    await expect(benchComment.getByLabel('Kommentar', { exact: true })).toHaveValue(clearedNote);
    await benchComment.getByLabel('Kommentar', { exact: true }).fill('');
    await benchComment.getByRole('button', { name: 'Gem kommentar', exact: true }).click();
    const emptyComment = bench.getByRole('button', { name: 'Tilføj kommentar', exact: true });
    await expect(emptyComment).toBeVisible();
    await emptyComment.scrollIntoViewIfNeeded();
    await evidence.screenshot('strength-active-comment-card');

    const deadlift = page.locator('.strength-active-card').filter({ hasText: 'Dødløft' });
    const deadliftComment = page.getByRole('dialog', { name: 'Kommentar til Dødløft' });
    await deadlift.getByRole('button', { name: 'Tilføj kommentar', exact: true }).click();
    const newComment = deadliftComment.getByLabel('Kommentar', { exact: true });
    await expect(newComment).toHaveValue('');
    await newComment.fill(addedNote);
    await deadliftComment.getByRole('button', { name: 'Gem kommentar', exact: true }).click();
    await expect(deadlift.getByRole('button', { name: addedNote, exact: true })).toBeVisible();
  });

  await evidence.step('Use the sticky footer and keep both comments after a save failure', async () => {
    const footer = page.locator('.strength-workout-footer');
    await expect(finish).toBeInViewport({ ratio: 1 });
    const bottom = () => footer.evaluate((element) => element.getBoundingClientRect().bottom);
    expect(await bottom()).toBeCloseTo(page.viewportSize().height, 0);
    for (const checkbox of await page.locator('.strength-active-card').getByRole('checkbox').all()) {
      await checkbox.check();
    }
    await expect(page.getByRole('region', { name: 'Træningsfremskridt' })).toContainText('5 af 5 øvelser færdige');
    await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
    const lastExercise = page.locator('.strength-active-card').filter({ hasText: 'Dødløft' });
    expect(await bottom()).toBeCloseTo(page.viewportSize().height, 0);
    const lastBounds = await lastExercise.boundingBox();
    const footerBounds = await footer.boundingBox();
    expect(lastBounds.y + lastBounds.height).toBeLessThanOrEqual(footerBounds.y + 1);
    await evidence.screenshot('strength-active-footer');

    await page.route('**/complete', (route) => route.fulfill({ status: 503 }), { times: 1 });
    await finish.click();
    const confirm = page.getByRole('dialog', { name: 'Afslut træning?' });
    await confirm.getByRole('button', { name: 'Gem træning' }).click();
    await expect(footer.getByRole('alert')).toBeVisible();
    await expect(lastExercise.getByRole('checkbox')).toBeChecked();
    await expect(page.getByText(editedNote, { exact: true })).toBeVisible();
    await expect(lastExercise.getByText(addedNote, { exact: true })).toBeVisible();
    await evidence.screenshot('strength-active-save-error');
    await finish.click();
    await confirm.getByRole('button', { name: 'Gem træning' }).click();
    const reflection = trainingReflection(page);
    await expect(reflection).toContainText('Din træning er gemt');
    await expect(reflection.getByRole('radio')).toHaveCount(10);
    await evidence.screenshot('diary-reflection-strength-questions');
    await page.route('**/api/diary/training-reflections', (route) => route.fulfill({ status: 503 }), { times: 1 });
    await reflection.getByText('Høj', { exact: true }).click();
    await reflection.getByText('God', { exact: true }).click();
    await expect(reflection.getByRole('alert')).toHaveText('Dine svar kunne ikke gemmes i dagbogen.');
    await expect(reflection.getByRole('radio', { name: 'Høj', exact: true })).toBeChecked();
    await expect(reflection.getByRole('radio', { name: 'God', exact: true })).toBeChecked();
    await evidence.screenshot('diary-reflection-strength-retry');
    await reflection.getByRole('button', { name: 'Prøv igen' }).click();
    await expect(page.getByRole('heading', { name: programName })).toBeVisible();
    await expect(reflection).toBeHidden();
  });

  await evidence.step('Read the saved comments from the calendar and confirm the program comment is unchanged', async () => {
    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
    const squat = page.locator('.strength-active-card').filter({ hasText: 'Squat' });
    await expect(squat.getByText(note, { exact: true })).toBeVisible();
    await expect(page.getByText(editedNote, { exact: true })).toHaveCount(0);
    await page.getByRole('link', { name: 'Afbryd og gå tilbage' }).click();
    await page.getByRole('alertdialog', { name: 'Forlad uden at gemme?' })
      .getByRole('button', { name: 'Forlad uden at gemme' }).click();
    await expect(page.getByRole('heading', { name: programName })).toBeVisible();
    await page.goto('/kalender');
    await page.getByRole('button', { name: new RegExp(`Styrke ${workoutName},.*Gennemført`) }).click();
    await page.getByRole('dialog', { name: workoutName }).getByRole('link', { name: 'Se detaljer' }).click();
    await expect(page).toHaveURL(/\/styrke\/resultater\//);
    const result = page.getByRole('region', { name: 'Øvelser' });
    await expect(result.locator('article').filter({ hasText: 'Squat' }).getByText(editedNote, { exact: true })).toBeVisible();
    await expect(result.locator('article').filter({ hasText: 'Dødløft' }).getByText(addedNote, { exact: true })).toBeVisible();
    await expect(result.getByText(clearedNote, { exact: true })).toHaveCount(0);
    await expect(result.getByText('Gennemført', { exact: true })).toHaveCount(names.length);
    expect(pageErrors).toBe(0);
    await evidence.screenshot('strength-active-comment-saved');
  });

  await evidence.step('Read the strength reflection in the private diary', async () => {
    const editor = await openDiaryEditor(page);
    await expect(editor).toBeVisible();
    const savedReflections = page.getByRole('region', { name: 'Træningsrefleksioner' });
    await expect(savedReflections).toContainText('Min energi under styrketræningen var høj. Træningen føltes god.');
    await savedReflections.scrollIntoViewIfNeeded();
    await evidence.screenshot('diary-reflection-strength-saved');
  });
});

test('save a protected post-workout reflection after a new run', async ({ page, evidence }) => {
  const reflection = trainingReflection(page);
  const diaryCode = ` ${randomUUID()} `;
  await page.goto('/login');
  const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
  await submitLogin(page, adminEmail);
  await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
  const { accessToken } = await (await login).json();
  const headers = { Authorization: `Bearer ${accessToken}` };
  async function updateDiaryProtection(currentCode, newCode) {
    try {
      const response = await page.request.put('/api/diary/protection', {
        headers, data: { currentCode, newCode, confirmation: newCode },
      });
      if (response.ok()) return;
    } catch {
      // Playwright request errors can contain the headers and body.
    }
    throw new Error('Could not update the synthetic diary protection.');
  }
  await updateDiaryProtection(null, diaryCode);

  try {
    await evidence.step('Save both reflection answers without opening the protected diary', async () => {
      await page.goto('/loeb/registrer');
      await page.getByLabel('Distance (km)', { exact: true }).fill('5,2');
      await page.getByRole('spinbutton', { name: 'Minutter', exact: true }).fill('30');
      await page.getByRole('button', { name: 'Gem resultat', exact: true }).click();
      await expect(reflection).toContainText('gemmes automatisk');
      await reflection.getByText('Middel', { exact: true }).click();
      await expect(reflection.getByRole('radio', { name: 'Middel', exact: true })).toBeChecked();
      await evidence.screenshot('diary-reflection-running-questions');
      const saved = page.waitForResponse(response => response.status() === 204 &&
        new URL(response.url()).pathname === '/api/diary/training-reflections');
      await reflection.getByText('Meget god', { exact: true }).click();
      await saved;
      await expect(page).toHaveURL(/\/loeb\/resultater\/[\da-f-]+$/);
      await expect(reflection).toBeHidden();
    });

    await evidence.step('Unlock the still-protected diary to read the run reflection', async () => {
      const editor = await openDiaryEditor(page, diaryCode, evidence);
      await expect(editor).toBeVisible();
      const savedReflections = page.getByRole('region', { name: 'Træningsrefleksioner' });
      await expect(savedReflections).toContainText('Min energi under løbeturen var middel. Løbeturen føltes meget god.');
      await savedReflections.scrollIntoViewIfNeeded();
      await evidence.screenshot('diary-reflection-running-saved');
    });
  } finally {
    await updateDiaryProtection(diaryCode, null);
  }
});

async function useSyntheticDiaryMicrophone(page, { denyFirst = false, wav } = {}) {
  await page.addInitScript(({ denyFirst, wav }) => {
    let attempts = 0;
    window.diaryTestMicrophone = { stopped: 0, played: false };
    navigator.mediaDevices.getUserMedia = async () => {
      if (denyFirst && attempts++ === 0) throw new DOMException('Denied by test', 'NotAllowedError');
      const context = new AudioContext();
      const destination = context.createMediaStreamDestination();
      window.diaryTestMicrophone.played = false;
      let source;
      if (wav) {
        const bytes = Uint8Array.from(atob(wav), value => value.charCodeAt(0));
        source = context.createBufferSource();
        source.buffer = await context.decodeAudioData(bytes.buffer);
      } else {
        source = context.createOscillator();
        source.frequency.value = 440;
      }
      source.connect(destination);
      await context.resume();
      source.start(context.currentTime + 0.15);
      if (!wav) source.stop(context.currentTime + 0.7);
      source.onended = () => { window.diaryTestMicrophone.played = true; };
      const [track] = destination.stream.getAudioTracks();
      const stop = track.stop.bind(track);
      track.stop = () => {
        if (track.readyState === 'ended') return;
        stop();
        window.diaryTestMicrophone.stopped++;
        context.close().catch(() => {});
      };
      return destination.stream;
    };
  }, { denyFirst, wav });
}

test('dictate, edit and save a Danish diary draft', async ({ page, evidence }, testInfo) => {
  const transcript = 'I dag gik jeg en tur i skoven. Bagefter læste jeg en bog.';
  const initialDraft = 'Første sætning var der allerede.';
  const editedDraft = `${initialDraft}\n\n${transcript}\n\nTilføjet med tastaturet (${testInfo.project.name}).`;
  const start = () => page.getByRole('button', { name: 'Diktér på dansk', exact: true });
  const stop = () => page.getByRole('button', { name: 'Stop og indsæt tekst', exact: true });
  let submissions = 0;
  await useSyntheticDiaryMicrophone(page, { denyFirst: true });
  await page.route('**/api/diary/state', async route => {
    const response = await route.fetch();
    const state = await response.json();
    await route.fulfill({ response, json: { ...state, dictationAvailable: true } });
  });
  await page.route('**/api/diary/dictation', async route => {
    submissions++;
    const request = route.request();
    expect(request.method()).toBe('POST');
    expect(request.headers()['content-type']).toBe('application/octet-stream');
    expect(request.postDataBuffer()?.length).toBeGreaterThan(0);
    if (submissions === 1) {
      await route.fulfill({ status: 503 });
      return;
    }
    await route.fulfill({ json: { text: transcript } });
  });
  await page.goto('/login');
  await submitLogin(page, adminEmail);
  await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
  const editor = await openDiaryEditor(page);

  async function expectMicrophoneInCorner(button) {
    await expect(button).toBeVisible();
    const position = await button.boundingBox();
    const viewport = page.viewportSize();
    expect(position.width).toBeGreaterThanOrEqual(44);
    expect(position.height).toBeGreaterThanOrEqual(44);
    expect(viewport.width - position.x - position.width).toBeGreaterThanOrEqual(8);
    expect(viewport.width - position.x - position.width).toBeLessThanOrEqual(32);
    const navigation = page.locator('.strength-bottom-nav');
    const lowerEdge = await navigation.isVisible() ? (await navigation.boundingBox()).y : viewport.height;
    expect(lowerEdge - position.y - position.height).toBeGreaterThanOrEqual(8);
    expect(lowerEdge - position.y - position.height).toBeLessThanOrEqual(32);
    expect(await button.evaluate(element => {
      const { x, y, width, height } = element.getBoundingClientRect();
      return element.contains(document.elementFromPoint(x + width / 2, y + height / 2));
    })).toBe(true);
    return position;
  }

  await evidence.step('Keep the microphone in the lower right while scrolling', async () => {
    const position = await expectMicrophoneInCorner(start());
    await expect(start().locator('.diary-microphone')).toBeVisible();
    await evidence.screenshot('voice01-floating-microphone');
    await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
    await expect.poll(() => page.evaluate(() => window.scrollY)).toBeGreaterThan(0);
    expect(await expectMicrophoneInCorner(start())).toEqual(position);
    await page.evaluate(() => window.scrollTo(0, 0));
    if (testInfo.project.name === 'mobile') {
      const originalViewport = page.viewportSize();
      await page.setViewportSize({ width: 360, height: originalViewport.height });
      await expectMicrophoneInCorner(start());
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
      await page.setViewportSize(originalViewport);
    }
  });

  await editor.fill(initialDraft);

  await evidence.step('Denied permission keeps the draft intact and can be retried', async () => {
    await start().click();
    await expect(page.getByText(/adgang til mikrofonen|mikrofontilladelse/i)).toBeVisible();
    await expect(editor).toHaveValue(initialDraft);
    await expect(start()).toBeEnabled();
    await evidence.screenshot('voice01-permission-denied');
  });

  await evidence.step('Cancel turns off the microphone without submitting audio', async () => {
    await start().click();
    await expect(page.getByText('Optager…', { exact: true })).toBeVisible();
    await expectMicrophoneInCorner(stop());
    await evidence.screenshot('voice01-recording');
    await page.getByRole('button', { name: 'Annuller optagelse', exact: true }).click();
    await expect.poll(() => page.evaluate(() => window.diaryTestMicrophone.stopped)).toBe(1);
    await expect(editor).toHaveValue(initialDraft);
    expect(submissions).toBe(0);
  });

  await evidence.step('A server failure preserves the draft and a retry inserts the transcript', async () => {
    for (const status of [503, 200]) {
      await start().click();
      await expect(stop()).toBeVisible();
      await expect.poll(() => page.evaluate(() => window.diaryTestMicrophone.played)).toBe(true);
      const response = page.waitForResponse(item =>
        new URL(item.url()).pathname === '/api/diary/dictation' && item.status() === status);
      await stop().click();
      await response;
      if (status === 503) {
        await expect(editor).toHaveValue(initialDraft);
        await expect(start()).toBeEnabled();
      }
    }
    await expect(editor).toHaveValue(`${initialDraft}\n\n${transcript}`);
    await expect.poll(() => page.evaluate(() => window.diaryTestMicrophone.stopped)).toBe(3);
    await evidence.screenshot('voice01-editable-transcript');
  });

  await evidence.step('Save the edited text through the ordinary diary flow and reopen it', async () => {
    await editor.fill(editedDraft);
    await page.getByRole('button', { name: 'Gem', exact: true }).click();
    const confirm = page.getByRole('button', { name: 'Gem ændringer', exact: true });
    const saved = page.getByText('Gemt', { exact: true });
    await expect(confirm.or(saved).first()).toBeVisible();
    if (await confirm.isVisible()) await confirm.click();
    await expect(saved).toBeVisible();
  });

  await evidence.step('Closing the diary stops an active microphone without sending audio', async () => {
    await start().click();
    await expect(stop()).toBeVisible();
    const uploadsBeforeClose = submissions;
    await page.getByRole('button', { name: 'Luk dagbogen', exact: true }).click();
    await expect(editor).toHaveCount(0);
    await expect.poll(() => page.evaluate(() => window.diaryTestMicrophone.stopped)).toBe(4);
    expect(submissions).toBe(uploadsBeforeClose);
    await page.reload();
    await expect(editor).toHaveValue(editedDraft);
    await evidence.screenshot('voice01-saved-diary');
  });
});

test('transcribe synthetic Danish speech with the local diary model', async ({ page, evidence }) => {
  const wavPath = process.env.FITNESS_DIARY_DICTATION_TEST_WAV;
  test.skip(!wavPath || !process.env.FITNESS_DIARY_DICTATION_TEST_MODEL, 'Requires the pinned model and a synthetic Danish WAV.');
  const wav = (await readFile(wavPath)).toString('base64');
  await useSyntheticDiaryMicrophone(page, { wav });
  await page.goto('/login');
  await submitLogin(page, adminEmail);
  await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
  const editor = await openDiaryEditor(page);
  await editor.fill('En eksisterende sætning.');

  await evidence.step('Recognize the spoken Danish sentence and preserve the existing draft', async () => {
    await page.getByRole('button', { name: 'Diktér på dansk', exact: true }).click();
    await expect(page.getByText('Optager…', { exact: true })).toBeVisible();
    await expect.poll(() => page.evaluate(() => window.diaryTestMicrophone.played), { timeout: 12_000 }).toBe(true);
    const transcribed = page.waitForResponse(response =>
      new URL(response.url()).pathname === '/api/diary/dictation', { timeout: 45_000 });
    await page.getByRole('button', { name: 'Stop og indsæt tekst', exact: true }).click();
    expect((await transcribed).status()).toBe(200);
    await expect(editor).toHaveValue(/^En eksisterende sætning\.\n\n.*regnbue.*himlen.*[.!?]$/is, { timeout: 15_000 });
    await expect.poll(() => page.evaluate(() => window.diaryTestMicrophone.stopped)).toBe(1);
    await evidence.screenshot('voice01-real-danish-transcript');
  });
});

test('add, replace and remove a private photo for a manual strength exercise', async ({ page, evidence }, testInfo) => {
  const program = `Billedtræning ${testInfo.project.name}`;
  const exercise = 'Eget kabelpres';
  const photo = page.getByRole('img', { name: `Billede af ${exercise}`, exact: true });
  const file = page.getByLabel('Billede (valgfrit)', { exact: true });
  const edit = () => page.getByRole('button', { name: `Rediger øvelsen ${exercise}`, exact: true }).click();
  const saveExercise = () => page.getByRole('button', { name: 'Gem øvelse', exact: true }).click();
  const saveWorkout = () => page.getByRole('button', { name: 'Gem træning', exact: true }).click();
  const upload = async (color) => {
    const base64 = await page.evaluate((fill) => {
      const canvas = document.createElement('canvas');
      canvas.width = 96;
      canvas.height = 72;
      const context = canvas.getContext('2d');
      context.fillStyle = fill;
      context.fillRect(0, 0, canvas.width, canvas.height);
      context.fillStyle = '#f1f5f9';
      context.fillRect(12, 34, 72, 4);
      context.fillRect(16, 20, 9, 32);
      context.fillRect(71, 20, 9, 32);
      return canvas.toDataURL('image/png').split(',')[1];
    }, color);
    await file.setInputFiles({ name: 'test-workout.png', mimeType: 'image/png', buffer: Buffer.from(base64, 'base64') });
  };
  const expectPhoto = async (channel) => {
    await expect(photo).toBeVisible();
    await expect(photo).toHaveAttribute('src', /^blob:/);
    await expect.poll(() => photo.evaluate((image, index) => {
      if (!image.complete || image.naturalWidth !== 96) return 0;
      const canvas = document.createElement('canvas');
      const context = canvas.getContext('2d');
      context.drawImage(image, 0, 0);
      return context.getImageData(4, 4, 1, 1).data[index];
    }, channel)).toBeGreaterThan(155);
  };

  await evidence.step('Validate the file picker and save a preview with a manual exercise', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/styrke/opret');
    await page.getByLabel('Navn på program').fill(program);
    await page.getByRole('button', { name: 'Opret program', exact: true }).click();
    await expect(page.getByRole('heading', { name: program })).toBeVisible();
    await page.getByRole('link', { name: /Tilføj træning/ }).click();
    await page.getByLabel('Navn på træning').fill('Øvelser med foto');

    const openManualExercise = async () => {
      await page.getByRole('button', { name: 'Vælg øvelse', exact: true }).click();
      await page.getByRole('button', { name: 'Øvelsen findes ikke? Opret selv' }).click();
    };
    const dialog = page.getByRole('dialog', { name: 'Tilføj øvelse' });
    let releaseModule;
    let markModuleRequested;
    const moduleGate = new Promise((resolve) => { releaseModule = resolve; });
    const moduleRequested = new Promise((resolve) => { markModuleRequested = resolve; });
    await page.route('**/js/strength-exercise-photo.js', async (route) => {
      markModuleRequested();
      await moduleGate;
      await route.continue();
    }, { times: 1 });

    try {
      await openManualExercise();
      await upload('#3262dc');
      await moduleRequested;
      await expect(dialog.getByRole('status')).toHaveText('Klargør billede…');
      await dialog.getByRole('button', { name: 'Annuller', exact: true }).click();
      await expect(dialog).toBeHidden();
      await openManualExercise();
      await page.getByLabel('Navn på øvelse').fill(exercise);
      await upload('#e24b43');
      await expect(dialog.getByRole('status')).toHaveText('Klargør billede…');
    } finally {
      releaseModule();
    }

    await expectPhoto(0);
    await dialog.getByRole('button', { name: 'Gem øvelse', exact: true }).scrollIntoViewIfNeeded();
    await evidence.screenshot('strength-custom-exercise-photo-preview');
    await file.setInputFiles({ name: 'test.svg', mimeType: 'image/svg+xml', buffer: Buffer.from('<svg/>') });
    await expect(dialog.getByRole('alert')).toContainText('Billedet kunne ikke bruges');
    await expectPhoto(0);
    await saveExercise();
    await saveWorkout();
    await expect(page.getByRole('heading', { name: program })).toBeVisible();
    await expectPhoto(0);
  });

  await evidence.step('Reopen the editor, replace the image and display it during training', async () => {
    await page.getByRole('link', { name: 'Rediger', exact: true }).click();
    await edit();
    await expectPhoto(0);
    await upload('#3262dc');
    await expectPhoto(2);
    await saveExercise();
    await saveWorkout();
    await expectPhoto(2);

    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
    await expectPhoto(2);
    await evidence.screenshot('strength-custom-exercise-photo-active');
    await page.getByRole('link', { name: 'Afbryd og gå tilbage' }).click();
    await page.getByRole('button', { name: 'Forlad uden at gemme' }).click();
    await expectPhoto(2);
  });

  await evidence.step('Remove the photo and keep the exercise', async () => {
    await page.getByRole('link', { name: 'Rediger', exact: true }).click();
    await edit();
    await expectPhoto(2);
    await page.getByRole('button', { name: 'Fjern billede', exact: true }).click();
    await expect(photo).toHaveCount(0);
    await saveExercise();
    await saveWorkout();
    await expect(page.getByText(exercise, { exact: true })).toBeVisible();
    await expect(photo).toHaveCount(0);
    await evidence.screenshot('strength-custom-exercise-photo-removed');
  });
});

test('view annual strength progression by year and exercise', async ({ page, evidence }, testInfo) => {
  const currentYear = Number(new Intl.DateTimeFormat('en', { timeZone: 'Europe/Copenhagen', year: 'numeric' }).format(new Date()));
  const year = page.getByRole('group', { name: 'Vælg år' });
  const summary = page.getByRole('region', { name: 'Årets styrketræning' });
  const exercise = page.getByLabel('Øvelse', { exact: true });
  const category = page.getByLabel('Kategori', { exact: true });
  const search = page.getByRole('searchbox', { name: 'Søg efter en øvelse' });
  const fixtureYear = new Date(Date.now() - 36 * 86_400_000).getUTCFullYear();

  async function pressPointOnPlot(point) {
    await point.evaluate(element => element.scrollIntoView({ block: 'center' }));
    const { x, y, width, height } = await point.boundingBox();
    const center = [x + width / 2, y + height / 2];
    if (testInfo.project.use.hasTouch) {
      await page.touchscreen.tap(...center);
    } else {
      await page.mouse.click(...center);
    }
  }

  await evidence.step('Choose an exercise by category and Danish alias and inspect a weighted point', async () => {
    const annualResult = page.waitForResponse(response => {
      const url = new URL(response.url());
      return response.ok() && url.pathname === '/api/strength/progression/year' &&
        url.searchParams.get('year') === String(fixtureYear);
    });
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await page.getByRole('link', { name: 'Profil og indstillinger' }).click();
    await page.getByRole('link', { name: /^Progression/ }).click();
    await expect(page.getByRole('heading', { name: 'Progression', exact: true })).toBeVisible();
    await expect(year).toContainText(String(currentYear));

    if (fixtureYear < currentYear) {
      await year.getByRole('button', { name: 'Forrige år' }).click();
    }
    await expect(year).toContainText(String(fixtureYear));
    const { workoutCount } = await (await annualResult).json();
    expect(workoutCount).toBeGreaterThan(0);
    await expect(summary.locator('strong')).toHaveText(String(workoutCount));
    await expect(summary.getByText('Gennemførte styrkepas', { exact: true })).toBeVisible();
    await expect(exercise).not.toHaveValue('');
    const changeExercise = page.getByRole('button', { name: 'Skift øvelse', exact: true });
    await expect(changeExercise).toHaveAttribute('aria-expanded', 'false');
    await expect(search).toBeHidden();
    await expect(page.locator('.strength-progression-plot')).toBeInViewport({ ratio: 1 });
    await expectAnnualOverviewLayout(page, year, summary);
    await evidence.screenshot('annual-strength-summary');
    if (testInfo.project.name === 'mobile') {
      const viewport = page.viewportSize();
      await page.setViewportSize({ ...viewport, width: 360 });
      await expectAnnualOverviewLayout(page, year, summary);
      await evidence.screenshot('annual-strength-summary-360');
      await page.setViewportSize(viewport);
    }

    await changeExercise.click();
    const hideFilters = page.getByRole('button', { name: 'Skjul filtre', exact: true });
    await expect(hideFilters).toHaveAttribute('aria-expanded', 'true');
    await category.selectOption({ label: 'Bryst' });
    await expect(exercise.locator('option', { hasText: 'Side Plank' })).toHaveCount(0);
    await exercise.selectOption({ label: 'Bench Press' });
    await expect(exercise).toHaveValue('catalog:bench-press:weight');
    await category.selectOption({ label: 'Alle kategorier' });
    await search.fill('baenkpres');
    await expect(exercise.locator('option[value="catalog:bench-press:weight"]')).toHaveCount(1);
    await hideFilters.click();
    await expect(search).toBeHidden();

    const graph = page.getByRole('article', { name: 'Bench Press' });
    const point = graph.getByRole('button', { name: /52,5 kg × 9 gent/ }).first();
    await expect(graph).toBeVisible();
    await expect(page.locator('.strength-progression-chart')).toHaveCount(1);
    const [measurementBox, plotBox] = await Promise.all([
      graph.locator('[aria-live="polite"]').boundingBox(),
      graph.locator('.strength-progression-plot svg').boundingBox(),
    ]);
    expect(measurementBox.y + measurementBox.height).toBeLessThan(plotBox.y);
    expect(plotBox.height).toBeGreaterThanOrEqual(145);
    const axisAlignment = await graph.locator('.strength-progression-plot').evaluate(plot => {
      const { top, height } = plot.querySelector('svg').getBoundingClientRect();
      return [...plot.querySelectorAll('.strength-progression-axis span')].map((label, index) => {
        const labelBox = label.getBoundingClientRect();
        return Math.abs(labelBox.top + labelBox.height / 2 - (top + height * (8 + 50 * index) / 116));
      });
    });
    expect(Math.max(...axisAlignment)).toBeLessThan(2);
    if (testInfo.project.use.hasTouch) {
      await pressPointOnPlot(point);
    } else {
      await point.focus();
      await point.press('Enter');
    }
    await expect(point).toHaveAttribute('aria-pressed', 'true');
    await expect(graph.locator('[aria-live="polite"]')).toContainText('52,5 kg × 9 gent.');
    await graph.getByText('Se registreringer som tabel').click();
    const result = graph.getByRole('table').getByRole('row').filter({ hasText: '52,5' }).first();
    await expect(result.getByRole('cell')).toHaveText(['52,5', '9']);
    await graph.evaluate(element => element.scrollIntoView({ block: 'center' }));
    await evidence.screenshot('annual-strength-weight');
  });

  await evidence.step('Show the timed chart and check the narrow mobile layout', async () => {
    await page.getByRole('button', { name: 'Skift øvelse', exact: true }).click();
    await search.fill('zzzzøvelse');
    await expect(exercise).toBeDisabled();
    await expect(page.getByText('Ingen øvelser matcher dine filtre.')).toBeVisible();
    await search.clear();
    await exercise.selectOption({ label: 'Side Plank' });
    await page.getByRole('button', { name: 'Skjul filtre', exact: true }).click();
    const graph = page.getByRole('article', { name: 'Side Plank' });
    await graph.getByText('Se registreringer som tabel').click();
    await expect(graph.getByRole('cell', { name: '1:16', exact: true })).toBeVisible();
    await expect(graph.getByRole('columnheader', { name: 'Varighed (min:sek)' })).toBeVisible();
    await expect(graph.getByRole('columnheader', { name: 'Vægt (kg)' })).toHaveCount(0);
    if (testInfo.project.use.hasTouch) {
      await page.setViewportSize({ width: 360, height: 844 });
      await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
    }
    await graph.evaluate(element => element.scrollIntoView({ block: 'center' }));
    await evidence.screenshot('annual-strength-duration');
  });

  await evidence.step('Retry a failed year and show empty and one-point states', async () => {
    const emptyYear = currentYear + 1;
    const url = `**/api/strength/progression/year?year=${emptyYear}`;
    await page.route(url, route => route.fulfill({ status: 503 }), { times: 1 });
    await page.goto(`/progression?aar=${emptyYear}`);
    await expect(page.getByRole('alert')).toBeVisible();
    await page.getByRole('button', { name: 'Prøv igen' }).click();
    await expect(summary.locator('strong')).toHaveText('0');
    await expect(page.getByText(`Du har ingen gennemførte styrketræninger i ${emptyYear}.`)).toBeVisible();
    await exercise.selectOption({ label: 'Side Plank' });
    await expect(page.getByText(`Du har ingen registreringer for øvelsen i ${emptyYear}.`)).toBeVisible();
    await expect(page.locator('.strength-progression-chart')).toHaveCount(0);
    await evidence.screenshot('annual-strength-empty');

    await page.route(url, route => route.fulfill({ json: { workoutCount: 1, exercises: [
      { key: 'catalog:side-plank:time', name: 'Side Plank', catalogExerciseId: 'side-plank', isTimed: true,
        days: [{ date: `${emptyYear}-01-01`, durationSeconds: 28 }] },
    ] } }), { times: 1 });
    await page.reload();
    const graph = page.getByRole('article', { name: 'Side Plank' });
    await expect(graph.getByRole('group', { name: 'Grafpunkter' }).getByRole('button')).toHaveCount(1);
    await expect(graph.locator('[aria-live="polite"]')).toContainText('0:28');
    await expect(graph.getByLabel('Første til seneste')).toHaveCount(0);
  });

  await evidence.step('Select the correct date when equal-weight points are close together', async () => {
    const fixture = currentYear + 1;
    await page.route(`**/api/strength/progression/year?year=${fixture}`, route => route.fulfill({
      json: { workoutCount: 3, exercises: [
        { key: 'catalog:bench-press:weight', name: 'Bench Press', catalogExerciseId: 'bench-press', isTimed: false,
          days: [
            { date: `${fixture}-01-05`, weight: 45, repetitions: 12 },
            { date: `${fixture}-01-06`, weight: 45, repetitions: 9 },
            { date: `${fixture}-05-01`, weight: 52.5, repetitions: 6 },
          ] },
      ] },
    }), { times: 1 });
    await page.reload();
    const graph = page.getByRole('article', { name: 'Bench Press' });
    const detail = graph.locator('[aria-live="polite"]');
    const first = graph.getByRole('button', { name: /45 kg × 12 gent/ });
    const second = graph.getByRole('button', { name: /45 kg × 9 gent/ });
    await expect(graph.getByLabel('Første til seneste').locator('dd'))
      .toHaveText(['45 kg × 12 gent.', '52,5 kg × 6 gent.']);
    await expect(detail).toContainText('52,5 kg × 6 gent.');
    await pressPointOnPlot(first);
    await expect(first).toHaveAttribute('aria-pressed', 'true');
    await expect(detail).toContainText('5. januar');
    await expect(detail).toContainText('45 kg × 12 gent.');
    await second.focus();
    await second.press('Enter');
    await expect(second).toHaveAttribute('aria-pressed', 'true');
    await expect(detail).toContainText('6. januar');
    await expect(detail).toContainText('45 kg × 9 gent.');
  });

  await evidence.step('Open the same year overview from the strength module', async () => {
    await page.getByRole('navigation', { name: 'Hovednavigation' })
      .getByRole('link', { name: 'Træning', exact: true }).click();
    await expect(page).toHaveURL('/styrke');
    await page.getByRole('link', { name: 'Se styrkeprogression' }).click();
    await expect(page).toHaveURL('/progression');
    await expect(page.getByRole('navigation', { name: 'Progression', exact: true })
      .getByRole('link', { name: 'Styrke', exact: true })).toHaveAttribute('aria-current', 'page');
    await expect(year).toContainText(String(currentYear));
  });
});

test('view earned strength badges and retry an interrupted load', async ({ page, evidence }, testInfo) => {
  const streak = page.getByRole('article', { name: 'Tre på stribe' });

  await evidence.step('Follow the old strength URL and retry loading the collection', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.route('**/api/badges', route => route.fulfill({ status: 503 }), { times: 1 });
    await page.goto('/styrke/milepaele');
    await expect(page).toHaveURL('/indstillinger/badges?kategori=styrke');
    await expect(page.getByRole('alert')).toContainText('Dine badges kunne ikke hentes.');
    await page.getByRole('button', { name: 'Prøv igen' }).click();
  });

  await evidence.step('Check the earned streak, record, and volume on the shared page', async () => {
    await expect(streak).toContainText('Optjent');
    await expect(streak.locator('.badge-medal')).toHaveAttribute('data-tier', '1');
    const record = page.getByRole('article', { name: 'Egen styrkerekord' });
    const volume = page.getByRole('article', { name: 'Ton for ton' });
    await expect(record.locator('.badge-medal')).not.toHaveAttribute('data-tier', '0');
    await expect(volume.locator('.badge-medal')).not.toHaveAttribute('data-tier', '0');
    await record.scrollIntoViewIfNeeded();
    await evidence.screenshot('strength-badges-earned');

    if (testInfo.project.use.hasTouch) {
      await page.setViewportSize({ width: 360, height: 844 });
      await page.evaluate(() => window.scrollTo(0, 0));
      await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
      await expect(page.getByRole('heading', { name: 'Badges', exact: true })).toBeVisible();
      await evidence.screenshot('strength-streak-360');
      await page.setViewportSize({ width: 390, height: 844 });
    }
  });

  await evidence.step('Show progress for a synthetic profile with two qualifying days', async () => {
    await page.route('**/api/badges', route => route.fulfill({ json: [
      { family: 9, value: 2, earnedLevels: 0, target: 3, milestones: [3] },
    ] }), { times: 1 });
    await page.reload();
    await expect(streak).toContainText('Låst');
    await expect(streak.locator('.badge-medal')).toHaveAttribute('data-tier', '0');
    await expect(streak).toContainText('2 af 3 træningsdage i træk');
    await expect(streak.getByRole('progressbar')).toHaveAttribute('value', '2');
    await evidence.screenshot('strength-streak-progress');
  });
});

test('find a catalog exercise and save a timed workout', async ({ page, evidence }, testInfo) => {
  const program = `Katalogtræning ${testInfo.project.name}`;
  const dialog = page.getByRole('dialog', { name: 'Vælg øvelse' });
  const form = page.getByRole('dialog', { name: 'Tilføj øvelse' });
  const search = dialog.getByRole('searchbox', { name: 'Søg efter en øvelse' });
  const minutes = (container) => container.getByRole('spinbutton', { name: 'Minutter' });
  const seconds = (container) => container.getByRole('spinbutton', { name: 'Sekunder' });

  await evidence.step('Open the catalog first and search English, Danish and keyboard spellings', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    await page.goto('/styrke/opret');
    await page.getByLabel('Navn på program').fill(program);
    await page.getByRole('button', { name: 'Opret program', exact: true }).click();
    await page.getByRole('link', { name: /Tilføj træning/ }).click();
    await page.getByLabel('Navn på træning').fill('Katalogpas');
    const openPicker = page.getByRole('button', { name: 'Vælg øvelse', exact: true });
    const createManual = dialog.getByRole('button', { name: 'Øvelsen findes ikke? Opret selv' });
    await page.route('**/api/strength/exercises', (route) => route.fulfill({ status: 503 }), { times: 1 });
    await openPicker.click();
    await expect(search).toBeFocused();
    await expect(dialog.getByRole('alert')).toBeVisible();
    await expect(createManual).toBeInViewport();
    await dialog.getByRole('button', { name: 'Prøv igen' }).click();
    await expect(dialog.getByRole('listitem')).toHaveCount(24);
    await search.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(openPicker).toBeFocused();
    await openPicker.click();
    await expect(search).toBeFocused();
    await expect(form).toBeHidden();
    const pickerToggle = dialog.getByRole('button', { name: 'Find øvelse', exact: true });
    const results = dialog.getByRole('listitem');
    await expect(results).toHaveCount(24);
    await pickerToggle.press('Enter');
    await expect(pickerToggle).toHaveAttribute('aria-expanded', 'false');
    await expect(results).toHaveCount(0);
    await search.fill('dødløft');
    await expect(pickerToggle).toHaveAttribute('aria-expanded', 'true');
    await expect(dialog.getByRole('button', { name: 'Vælg Deadlift', exact: true })).toBeVisible();
    await search.clear();
    await expect(createManual).toBeInViewport();
    await evidence.screenshot('strength-catalog-default-picker');
    if (testInfo.project.name === 'mobile') {
      const viewport = page.viewportSize();
      await page.setViewportSize({ ...viewport, width: 360 });
      await expect(search).toBeInViewport({ ratio: 1 });
      await expect(createManual).toBeInViewport({ ratio: 1 });
      expect((await createManual.boundingBox()).height).toBeGreaterThanOrEqual(44);
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
      await evidence.screenshot('strength-catalog-default-picker-360');
      await page.setViewportSize(viewport);
    }

    await expect(dialog.getByText('Viser 24 af 255 øvelser', { exact: true })).toBeVisible();
    await expect(dialog.getByRole('listitem')).toHaveCount(24);
    const showMore = dialog.getByRole('button', { name: 'Vis flere øvelser' });
    await showMore.press('Enter');
    await expect(results).toHaveCount(48);
    await expect(results.nth(24).getByRole('button')).toBeFocused();

    const category = dialog.getByLabel('Kategori');
    await category.selectOption({ label: 'Arme' });
    await expect(results).toHaveCount(24);
    await showMore.press('Enter');
    await expect(showMore).toHaveCount(0);
    await expect(results.nth(24).getByRole('button')).toBeFocused();
    await evidence.screenshot('strength-expanded-catalog-keyboard-paging');
    await category.selectOption({ label: 'Alle kategorier' });

    const deadlift = dialog.getByRole('button', { name: 'Vælg Deadlift', exact: true });
    for (const query of ['deadlift', 'dødløft', 'doedloeft']) {
      await search.fill(query);
      await expect(deadlift).toBeVisible();
    }
    await category.selectOption({ label: 'Arme' });
    await expect(dialog.getByText('Ingen øvelser matcher din søgning.')).toBeVisible();
    await category.selectOption({ label: 'Hele kroppen' });
    await expect(deadlift).toBeVisible();

    await category.selectOption({ label: 'Ben' });
    const romanianDeadlift = dialog.getByRole('button', { name: 'Vælg Romanian Deadlift', exact: true });
    for (const query of ['rumænsk dødløft', 'rumaensk doedloeft']) {
      await search.fill(query);
      await expect(romanianDeadlift).toBeVisible();
    }
    await search.fill('benpres');
    const legPress = dialog.getByRole('button', { name: 'Vælg Leg Press', exact: true });
    await expect(legPress).toBeVisible();
    const illustration = dialog.getByRole('img', { name: 'Illustration af benpres.', exact: true });
    await expect(illustration).toBeVisible();
    await expect.poll(() => illustration.evaluate((image) => image.naturalWidth)).toBeGreaterThan(0);
    const credits = dialog.getByRole('link', { name: /Kilder og billedkreditering/ });
    await expect(credits).toHaveAttribute('href', '/images/exercises/attribution.html');
    await evidence.screenshot('strength-expanded-catalog-danish-search');

    await legPress.click();
    await expect(form.getByLabel('Navn på øvelse')).toBeFocused();
    await expect(form.getByLabel('Navn på øvelse')).toHaveValue('Leg Press');
    await expect(form.getByRole('spinbutton', { name: 'Vægt (kg)' })).toBeVisible();
    await form.getByRole('spinbutton', { name: 'Vægt (kg)' }).fill('20');
    await form.getByRole('button', { name: 'Gem øvelse' }).click();
  });

  await evidence.step('Save a wall sit using minutes and seconds and reopen the workout', async () => {
    await page.getByRole('button', { name: 'Vælg øvelse', exact: true }).click();
    await dialog.getByLabel('Kategori').selectOption({ label: 'Ben' });
    await search.fill('vægsidning');
    await expect(dialog.getByRole('img', { name: 'Illustration af vægsidning.', exact: true })).toBeVisible();
    await dialog.getByRole('button', { name: 'Vælg Wall Sit', exact: true }).click();
    await expect(form.getByRole('spinbutton', { name: 'Vægt (kg)' })).toHaveCount(0);
    await minutes(form).fill('1');
    await seconds(form).fill('15');
    await expect(minutes(form)).toHaveValue('1');
    await expect(seconds(form)).toHaveValue('15');
    await evidence.screenshot('strength-expanded-catalog-wall-sit-duration');
    await form.getByRole('button', { name: 'Gem øvelse' }).click();
    await page.getByRole('button', { name: 'Gem træning', exact: true }).click();
    await expect(page.getByRole('heading', { name: program })).toBeVisible();

    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
    const wallSit = page.locator('.strength-active-card').filter({ hasText: 'Wall Sit' });
    await expect(minutes(wallSit)).toHaveValue('1');
    await expect(seconds(wallSit)).toHaveValue('15');
    await seconds(wallSit).fill('26');
    await wallSit.getByRole('checkbox').check();
    await expect(seconds(wallSit)).toHaveValue('26');
    await expect(wallSit.getByRole('checkbox')).toBeChecked();
    await evidence.screenshot('strength-expanded-catalog-active-duration');
    await page.getByRole('button', { name: 'Gem og afslut træning' }).click();
    await page.getByRole('dialog', { name: 'Afslut træning?' }).getByRole('button', { name: 'Gem træning' }).click();
    await trainingReflection(page).getByRole('button', { name: 'Spring over' }).click();
    await expect(page.getByRole('heading', { name: program })).toBeVisible();

    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
    await expect(wallSit.getByText(/Sidst: .*1 min 26 sek/)).toBeVisible();
  });
});

test('switch a catalog exercise during an active strength workout', async ({ page, evidence }, testInfo) => {
  const suffix = testInfo.project.name;
  const programName = `Program til øvelsesskift ${suffix}`;
  const workoutName = `Pas til øvelsesskift ${suffix}`;
  const originalNote = 'Syntetisk kommentar til squat';
  await page.goto('/login');
  const login = page.waitForResponse(response => response.ok() && new URL(response.url()).pathname === '/api/auth/login');
  await submitLogin(page, adminEmail);
  await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
  const { accessToken } = await (await login).json();
  const headers = { Authorization: `Bearer ${accessToken}` };
  let program;
  try {
    const response = await page.request.post('/api/strength/programs', {
      headers,
      data: { name: programName, workouts: [{ name: workoutName, exercises: [
        { name: 'Squat', catalogExerciseId: 'squat', weight: 40, sets: 4, repetitions: 8, note: originalNote },
      ] }] },
    });
    expect(response.status()).toBe(201);
    program = await response.json();
  } catch {
    throw new Error('Could not create the synthetic exercise swap program.');
  }
  const activeUrl = `/styrke/${program.id}/træninger/${program.workouts[0].id}/aktiv`;
  const card = page.locator('.strength-active-card');
  await page.goto(activeUrl);
  const weight = card.getByLabel('Vægt (kg)', { exact: true });
  const confirmation = page.getByRole('dialog', { name: 'Bekræft øvelsesskift' });

  async function findWallSit() {
    await card.getByRole('button', { name: 'Skift øvelse for Squat' }).click();
    const catalog = page.getByRole('dialog', { name: 'Skift Squat' });
    await catalog.getByLabel('Kategori').selectOption({ label: 'Ben' });
    await catalog.getByLabel('Søg efter en øvelse').fill('vægsidning');
    const result = catalog.getByRole('button', { name: 'Vælg Wall Sit', exact: true });
    await expect(result).toBeVisible();
    return result;
  }

  await evidence.step('Cancel the swap and retain the entered workout values', async () => {
    await weight.fill('65');
    await weight.press('Tab');
    await card.getByRole('checkbox').check();
    const candidate = await findWallSit();
    await evidence.screenshot('str08-catalog-search');
    await candidate.click();
    await expect(confirmation).toContainText('Skift fra Squat til Wall Sit');
    await expect(confirmation).toContainText('nulstilles ved skift');
    await evidence.screenshot('str08-confirm-swap');
    await confirmation.getByRole('button', { name: 'Behold øvelsen' }).click();
    await expect(weight).toHaveValue('65');
    await expect(card.getByRole('checkbox')).toBeChecked();
    await expect(card.getByText(originalNote, { exact: true })).toBeVisible();
  });

  await evidence.step('Confirm the swap and save the time-based exercise', async () => {
    await (await findWallSit()).click();
    await confirmation.getByRole('button', { name: 'Skift øvelse', exact: true }).click();
    await expect(card.getByText('Wall Sit', { exact: true })).toBeVisible();
    await expect(weight).toHaveCount(0);
    await expect(card.getByRole('spinbutton', { name: 'Sekunder' })).toHaveValue('30');
    await expect(card.getByRole('checkbox')).not.toBeChecked();
    await expect(card.getByText(originalNote, { exact: true })).toHaveCount(0);
    await evidence.screenshot('str08-timed-replacement');
    await card.getByRole('spinbutton', { name: 'Sekunder' }).fill('42');
    await card.getByRole('checkbox').check();
    await page.getByRole('button', { name: 'Gem og afslut træning' }).click();
    await page.getByRole('dialog', { name: 'Afslut træning?' }).getByRole('button', { name: 'Gem træning' }).click();
    await trainingReflection(page).getByRole('button', { name: 'Spring over' }).click();
    await expect(page.getByRole('heading', { name: programName, exact: true })).toBeVisible();
  });

  await evidence.step('Read the replacement in history and reopen the unchanged template', async () => {
    const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
    let completedId;
    try {
      const response = await page.request.get(`/api/calendar?from=${today}&to=${today}`, { headers });
      expect(response.ok()).toBe(true);
      const { activities } = await response.json();
      completedId = activities.find(item => item.title === workoutName && item.strengthCompletionId)?.strengthCompletionId;
      expect(completedId).toBeTruthy();
    } catch {
      throw new Error('Could not find the synthetic saved strength workout.');
    }
    await page.goto(`/styrke/resultater/${completedId}`);
    const history = page.locator('.completed-strength-exercise');
    await expect(history).toContainText('Wall Sit');
    await expect(history).toContainText('3 × 0 min 42 sek');
    await evidence.screenshot('str08-saved-replacement');
    await page.goto(activeUrl);
    await expect(card.getByText('Squat', { exact: true })).toBeVisible();
    await expect(weight).toHaveValue('40');
    await expect(card.getByText(originalNote, { exact: true })).toBeVisible();
    await evidence.screenshot('str08-original-template');
  });
});

test('enter a weight and reuse personal catalog history across programs', async ({ page, evidence }, testInfo) => {
  const card = page.locator('.strength-active-card').filter({ hasText: 'Squat' });
  const weight = card.getByRole('textbox', { name: 'Vægt (kg)' });
  const finish = page.getByRole('button', { name: 'Gem og afslut træning' });

  async function createProgram(name, plannedWeight) {
    await page.goto('/styrke/opret');
    await page.getByLabel('Navn på program').fill(name);
    await page.getByRole('button', { name: 'Opret program', exact: true }).click();
    await page.getByRole('link', { name: /Tilføj træning/ }).click();
    await page.getByLabel('Navn på træning').fill('Squatpas');
    await page.getByRole('button', { name: 'Vælg øvelse', exact: true }).click();
    const picker = page.getByRole('dialog', { name: 'Vælg øvelse' });
    const dialog = page.getByRole('dialog', { name: 'Tilføj øvelse' });
    await picker.getByRole('searchbox').fill('knæbøjning');
    await picker.getByRole('button', { name: 'Vælg Squat', exact: true }).click();
    await dialog.getByRole('spinbutton', { name: 'Vægt (kg)' }).fill(plannedWeight);
    await dialog.getByRole('spinbutton', { name: 'Sæt', exact: true }).fill('2');
    await dialog.getByRole('spinbutton', { name: 'Gentagelser', exact: true }).fill('15');
    await dialog.getByRole('button', { name: 'Gem øvelse' }).click();
    await page.getByRole('button', { name: 'Gem træning', exact: true }).click();
    await expect(page.getByRole('heading', { name })).toBeVisible();
    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
  }

  await evidence.step('Reject invalid weight and save a Danish decimal weight', async () => {
    await page.goto('/login');
    await submitLogin(page, adminEmail);
    await expect(page.getByRole('heading', { name: 'Hej, Testadministrator' })).toBeVisible();
    const program = `Historik A ${testInfo.project.name}`;
    await createProgram(program, '0');
    await weight.fill('25,5');
    await weight.press('Tab');
    await expect(weight).toHaveValue('25,5');
    await expect(weight).not.toHaveAttribute('aria-invalid', 'true');
    await weight.fill('');
    await weight.press('Tab');
    await expect(weight).toHaveAttribute('aria-invalid', 'true');
    await weight.fill('1001');
    await weight.press('Tab');
    await expect(weight).toHaveAttribute('aria-invalid', 'true');
    await expect(finish).toBeDisabled();
    await evidence.screenshot('strength-weight-validation');

    await card.getByRole('button', { name: 'Øg vægten' }).click();
    await expect(weight).toHaveValue('28');
    await card.getByRole('button', { name: 'Sænk vægten' }).click();
    await expect(weight).toHaveValue('25,5');
    await expect(weight).not.toHaveAttribute('aria-invalid', 'true');
    await card.getByRole('checkbox').check();
    await finish.click();
    await page.getByRole('dialog', { name: 'Afslut træning?' }).getByRole('button', { name: 'Gem træning' }).click();
    await trainingReflection(page).getByRole('button', { name: 'Spring over' }).click();
    await expect(page.getByRole('heading', { name: program })).toBeVisible();
  });

  await evidence.step('Show the prior effort and prefer an explicit plan over the last weight', async () => {
    const program = `Historik B ${testInfo.project.name}`;
    await createProgram(program, '35');
    await expect(weight).toHaveValue('35');
    await expect(card.getByText('Sidst: 25,5 kg · 2 × 15', { exact: true })).toBeVisible();
    await evidence.screenshot('strength-weight-planned-with-history');

    await weight.fill('38.25');
    await weight.press('Tab');
    await expect(weight).toHaveValue('38,25');
    await page.getByRole('link', { name: 'Afbryd og gå tilbage' }).click();
    await page.getByRole('button', { name: 'Forlad uden at gemme' }).click();
    await expect(page.getByRole('heading', { name: program })).toBeVisible();
  });

  await evidence.step('Prefill the last saved weight when the plan has no weight', async () => {
    await page.getByRole('link', { name: 'Rediger', exact: true }).click();
    const editSquat = page.getByRole('button', { name: 'Rediger øvelsen Squat' });
    await editSquat.click();
    const dialog = page.getByRole('dialog', { name: 'Rediger øvelse' });
    await expect(dialog.getByRole('textbox', { name: 'Navn på øvelse' })).toBeFocused();
    await dialog.getByRole('spinbutton', { name: 'Vægt (kg)' }).fill('0');
    await dialog.getByRole('button', { name: 'Gem øvelse' }).click();
    await expect(editSquat.getByText(/^0 kg/)).toBeVisible();
    await page.getByRole('button', { name: 'Gem træning', exact: true }).click();
    await page.getByRole('link', { name: 'Start træning', exact: true }).click();
    await expect(weight).toHaveValue('25,5');
    await expect(card.getByText('Sidst: 25,5 kg · 2 × 15', { exact: true })).toBeVisible();
    await evidence.screenshot('strength-weight-prefilled');
  });
});
