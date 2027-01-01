import { spawn } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { fileURLToPath } from 'node:url';

const origin = process.env.FITNESS_BROWSER_ORIGIN;
const password = process.env.FITNESS_BROWSER_PASSWORD;
if (origin !== 'https://127.0.0.1:47192' || !/^Browser!1a-[0-9a-f]{48}$/.test(password ?? '')) {
  throw new Error('Start the isolated test host through Playwright.');
}

const workspace = await mkdtemp(join(tmpdir(), 'fitnessapp-browser-'));
const certificate = join(workspace, 'localhost.pem');
const certificateKey = join(workspace, 'localhost.key');
const database = join(workspace, 'browser-tests.db');
const project = fileURLToPath(new URL('../../src/FitnessApp.Server/FitnessApp.Server.csproj', import.meta.url));
const serverDirectory = dirname(project);
const server = join(serverDirectory, 'bin', 'Debug', 'net10.0', 'FitnessApp.Server.dll');
const root = fileURLToPath(new URL('../../', import.meta.url));

let child;
let stopping = false;
process.on('SIGTERM', () => {
  stopping = true;
  child?.kill();
});

function run(command, args, options = {}) {
  if (stopping) return Promise.reject(new Error('Test host stopped.'));
  return new Promise((resolve, reject) => {
    child = spawn(command, args, { stdio: ['ignore', 'inherit', 'inherit'], ...options });
    child.once('error', reject);
    child.once('close', (code) => {
      child = undefined;
      if (code === 0 || stopping) resolve();
      else reject(new Error(`${command} exited with status ${code}.`));
    });
  });
}

function seedStrengthProgression() {
  // Seed historical snapshots only in the temporary database owned by this test host.
  const db = new DatabaseSync(database);
  try {
    const owner = db.prepare('SELECT Id FROM AspNetUsers WHERE NormalizedEmail = ?')
      .get('BROWSER-ADMIN@EXAMPLE.TEST').Id;
    const session = db.prepare(`INSERT INTO CompletedWorkouts
      (Id, UserId, CompletionId, ProgramId, WorkoutId, WorkoutName, CompletedAt)
      VALUES (?, ?, ?, ?, ?, 'Testpas', ?)`);
    const exercise = db.prepare(`INSERT INTO CompletedWorkoutExercises
      (Id, CompletedWorkoutId, Name, Weight, Sets, Repetitions, IsCompleted, Position, CatalogExerciseId, DurationSeconds)
      VALUES (?, ?, ?, ?, ?, ?, 1, ?, ?, ?)`);
    for (const [age, weight, repetitions, seconds] of [[60, 32.5, 8, 38], [48, 45, 10, 60], [36, 52.5, 9, 76]]) {
      const id = randomUUID();
      const date = new Date(Date.now() - age * 86_400_000).toISOString().slice(0, 10);
      session.run(id, owner, randomUUID(), randomUUID(), randomUUID(), `${date} 12:00:00`);
      exercise.run(randomUUID(), id, 'Bench Press', String(weight), 2, repetitions, 0, 'bench-press', null);
      exercise.run(randomUUID(), id, 'Side Plank', '0', 2, 1, 1, 'side-plank', seconds);
    }
    const localDate = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
    const calendarDay = Date.parse(`${localDate}T00:00:00Z`);
    for (const age of [3, 2, 1, 1]) {
      const id = randomUUID();
      const date = new Date(calendarDay - age * 86_400_000).toISOString().slice(0, 10);
      session.run(id, owner, randomUUID(), randomUUID(), randomUUID(), `${date} 12:00:00`);
      exercise.run(randomUUID(), id, 'Testøvelse', '0', 2, 1, 0, null, null);
    }
  } finally {
    db.close();
  }
}

function seedNutritionCatalogue() {
  const db = new DatabaseSync(database);
  try {
    db.prepare(`INSERT INTO FridaCatalogueReleases (Id, Version, SourceUrl, Checksum, FoodCount, ImportedAtUtc)
      VALUES ('frida', 'test', 'test', 'test', 2, '2025-01-01 00:00:00')`).run();
    const insert = db.prepare(`INSERT INTO FridaFoods
      (FoodId, DanishName, FoodGroup, SearchName, PublishedNutrientsJson, EnergyKcalPer100g, ProteinPer100g,
       CarbohydratePer100g, FatPer100g, SugarPer100g)
      VALUES (?, ?, 'Testfødevarer', ?, '{}', ?, ?, ?, ?, ?)`);
    insert.run(900001, 'Testgryn', 'testgryn', '122.26', '8.44', '22.28', '1.24', '3.26');
    insert.run(900002, 'Testfrugt', 'testfrugt', '52', '0', '14', '0.2', null);
  } finally {
    db.close();
  }
}

function seedNotificationJourneys() {
  const db = new DatabaseSync(database);
  try {
    const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Copenhagen' }).format(new Date());
    const dateAfter = days => new Date(Date.parse(today) + days * 86_400_000).toISOString().slice(0, 10);
    const user = db.prepare(`INSERT INTO AspNetUsers
      (Id, DisplayName, UserName, NormalizedUserName, Email, NormalizedEmail, PasswordHash, SecurityStamp, ConcurrencyStamp,
       AccessFailedCount, ApprovalStatus, EmailConfirmed, LockoutEnabled, PhoneNumberConfirmed, TwoFactorEnabled)
      SELECT ?, 'Testbruger', ?, ?, ?, ?, PasswordHash, ?, ?, 0, 1, 1, 1, 0, 0
      FROM AspNetUsers WHERE NormalizedEmail = 'BROWSER-ADMIN@EXAMPLE.TEST'`);
    const role = db.prepare(`INSERT INTO AspNetUserRoles (UserId, RoleId)
      SELECT ?, Id FROM AspNetRoles WHERE NormalizedName = 'USER'`);
    const settings = db.prepare(`INSERT INTO UserSettings
      (UserId, IsGarminDemoConnected, DetailedPushPreviews, DiaryRemindersEnabled, RunningNotificationsEnabled,
       StrengthNotificationsEnabled, MealRemindersEnabled, NutritionProgressEnabled)
      VALUES (?, 0, 0, 0, 0, 0, 0, 0)`);
    const goal = db.prepare(`INSERT INTO PersonalGoals (Id, UserId, Title, DueDate, Version) VALUES (?, ?, ?, ?, ?)`);
    const notice = db.prepare(`INSERT INTO InAppNotifications
      (Id, UserId, Kind, SourceKey, Title, Message, TargetPath, CreatedAtUtc, FoodSequence, PreviousFoodSequence)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, 0, 0)`);

    // Each browser viewport uses a separate approved synthetic account in this temporary database.
    for (const viewport of ['desktop', 'mobile']) {
      const email = `notif01-${viewport}@example.test`;
      const owner = randomUUID();
      const datedGoal = randomUUID().toUpperCase();
      const weeklyGoal = randomUUID().toUpperCase();
      const now = new Date().toISOString();
      user.run(owner, email, email.toUpperCase(), email, email.toUpperCase(), randomUUID(), randomUUID());
      role.run(owner);
      settings.run(owner);
      // EF binds SQLite GUID values in uppercase, including the optimistic version comparison.
      goal.run(datedGoal, owner, 'Løb fem kilometer', dateAfter(3), randomUUID().toUpperCase());
      goal.run(weeklyGoal, owner, 'Øv balance', null, randomUUID().toUpperCase());
      notice.run(randomUUID().toUpperCase(), owner, 2, 'test-meal-today', 'Husk din kost i dag',
        'Testpåmindelse til dagens kost.', `/kost?dato=${today}`, now);
      notice.run(randomUUID().toUpperCase(), owner, 2, 'test-meal-yesterday', 'Husk din morgenmad',
        'Testpåmindelse til en anden kostdag.', `/kost?dato=${dateAfter(-1)}&maaltid=Breakfast`, now);
      notice.run(randomUUID().toUpperCase(), owner, 6, 'test-goal-dated', 'Husk dit mål',
        `Løb fem kilometer · Måldato ${dateAfter(3)}`, `/maal?maal=${datedGoal.toLowerCase()}`, now);
      notice.run(randomUUID().toUpperCase(), owner, 6, 'test-goal-weekly', 'Husk dit mål',
        'Øv balance · Ingen måldato', `/maal?maal=${weeklyGoal.toLowerCase()}`, now);
      notice.run(randomUUID().toUpperCase(), owner, 0, 'test-calendar', 'Se din kalender',
        'Testpåmindelse til kalenderen.', `/kalender?dato=${today}`, now);
    }
  } finally {
    db.close();
  }
}


try {
  await run('dotnet', ['build', project, '--configuration', 'Debug',
    '--disable-build-servers', '-m:1', '-p:BuildInParallel=false'], { cwd: root });
  await run('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-noenc', '-days', '1',
    '-subj', '/CN=localhost', '-addext', 'subjectAltName=IP:127.0.0.1',
    '-out', certificate, '-keyout', certificateKey], { stdio: 'ignore' });

  // Allow only runtime settings explicitly created for this invocation.
  const runtime = {
    cwd: serverDirectory,
    env: {
      PATH: process.env.PATH,
      // Development loads the hosted client's local static assets. Use a fresh
      // home directory so it cannot load the developer's User Secrets.
      HOME: workspace,
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: origin,
      Kestrel__Certificates__Default__Path: certificate,
      Kestrel__Certificates__Default__KeyPath: certificateKey,
      ConnectionStrings__DefaultConnection: `Data Source="${database.replaceAll('"', '""')}";Pooling=False`,
      DataProtection__KeyRingPath: join(workspace, 'key-ring'),
      Authentication__Jwt__SigningKey: randomBytes(48).toString('base64'),
      // Desktop and mobile cases share one loopback address.
      Authentication__LoginRateLimit__PermitLimit: '20',
      PublicApp__BaseUrl: origin,
      Email__Transport: 'Pickup',
      Email__PickupDirectory: join(workspace, 'email-pickup'),
      Logging__LogLevel__Default: 'Warning',
      BootstrapAdmin__Email: 'browser-admin@example.test',
      BootstrapAdmin__DisplayName: 'Testadministrator',
      BootstrapAdmin__Password: password,
    },
  };

  const dictationModel = process.env.FITNESS_DIARY_DICTATION_TEST_MODEL;
  if (dictationModel) {
    runtime.env.DiaryDictation__ModelPath = dictationModel;
    const nativeLibraries = process.env.FITNESS_DIARY_DICTATION_TEST_LIBS;
    if (nativeLibraries) runtime.env.LD_LIBRARY_PATH = nativeLibraries;
  }

  await run('dotnet', [server, 'bootstrap-admin'], runtime);
  seedStrengthProgression();
  seedNutritionCatalogue();
  seedNotificationJourneys();
  delete runtime.env.BootstrapAdmin__Password;
  await run('dotnet', [server], runtime);
} catch (error) {
  if (!stopping) {
    console.error(error.message);
    process.exitCode = 1;
  }
} finally {
  await rm(workspace, { recursive: true, force: true });
}
