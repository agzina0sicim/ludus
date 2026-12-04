import { test, expect, type Page, type APIRequestContext, type TestInfo } from '@playwright/test';
import { readFile, mkdir, unlink, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { createHash } from 'node:crypto';

const directory = process.env.LUDUS_E2E_DIRECTORY;
test.skip(!directory, 'Set LUDUS_E2E_DIRECTORY to an isolated Ludus test instance directory.');
let key: string;
let rootId: number;
let platformId: number;
let profileId: number;
const title = `Ludus Test ${Date.now()}`;
const administrator = 'ludus-e2e';
const administratorPassword = 'Ludus-e2e-password-2026';
async function authorized(request: APIRequestContext, path: string, method = 'GET', data?: unknown) {
  const response = await request
    .fetch(`/api/v1/${path}`, {
      method,
      headers: { 'X-Api-Key': key },
      ...(data === undefined ? {} : { data }),
    })
    .catch(() => {
      throw new Error(`Test API unavailable: ${method} ${path}`);
    });
  expect(response.ok(), `${method} ${path}: ${response.status()}`).toBeTruthy();
  return response.status() === 204 ? undefined : response.json();
}
async function signIn(page: Page) {
  await page.goto('/');
  const setup = page.getByRole('heading', { name: 'Set up administrator account', exact: true });
  const login = page.getByRole('form', { name: 'Sign in', exact: true });
  await expect(setup.or(login)).toBeVisible();
  if (await setup.isVisible().catch(() => false)) {
    const setupToken = (await readFile(join(directory!, 'config/account-setup-token'), 'utf8')).trim();
    await page.getByLabel('Setup token', { exact: true }).fill(setupToken);
    await page.getByLabel('Username', { exact: true }).fill(administrator);
    await page.getByLabel('Password (at least 12 characters)', { exact: true }).fill(administratorPassword);
    await page.getByLabel('Confirm password', { exact: true }).fill(administratorPassword);
    await page.getByRole('button', { name: 'Create account', exact: true }).click();
  } else {
    await page.getByLabel('Username', { exact: true }).fill(administrator);
    await page.getByLabel('Password', { exact: true }).fill(administratorPassword);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  }
  await expect(page.getByRole('heading', { name: 'Library', exact: true })).toBeVisible();
}
test.beforeAll(async ({ request }) => {
  if (!directory) return;
  const persistedKey = join(directory, 'e2e-api-key');
  key = (
    await readFile(join(directory, 'config/bootstrap-api-key'), 'utf8').catch(() =>
      readFile(persistedKey, 'utf8'),
    )
  ).trim();
  await writeFile(persistedKey, key, { mode: 0o600 });
  const platforms = (await authorized(request, 'platforms')) as { id: number; slug: string }[];
  platformId = platforms.find((item) => item.slug === 'nes')!.id;
  const profiles = (await authorized(request, 'profiles')) as {
    profile: { id: number; platformId: number };
  }[];
  profileId = profiles.find((item) => item.profile.platformId === platformId)?.profile.id ?? 0;
  if (!profileId) {
    const profile = await authorized(request, 'profiles', 'POST', {
      name: 'NES E2E',
      platformId,
      minimumScore: 0,
      allowUpgrades: true,
      upgradeUntilScore: 100,
      allowedRegions: [],
      excludedRegions: [],
      rejectBeta: true,
      rejectDemo: true,
      rejectPrototype: true,
      allowUpdates: true,
      allowDlc: true,
      formats: [],
    });
    profileId = profile.id;
  }
  const path = resolve(directory, `roms/e2e-${Date.now()}`);
  await mkdir(path, { recursive: true });
  const root = await authorized(request, 'root-folders', 'POST', { name: title, path });
  rootId = root.id;
});

test('production library, DAT scan, signed ROM download and all configuration routes', async ({
  page,
  request,
}, info) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => {
    if (message.type() === 'error' && /Content Security Policy|Refused to|violates/i.test(message.text()))
      errors.push(message.text());
  });
  await signIn(page);
  const sidebar = page.locator('#sidebar');
  const main = page.getByRole('main');
  expect(await page.getByRole('banner').boundingBox()).toMatchObject({ x: 0, y: 0, height: 60 });
  expect(await sidebar.boundingBox()).toMatchObject({ x: 0, y: 60, width: 210 });
  expect(await main.boundingBox()).toMatchObject({ x: 210, y: 60 });
  const { id: gameId } = (await authorized(request, 'games', 'POST', {
    title,
    platformId,
    rootFolderId: rootId,
    qualityProfileId: profileId,
    monitored: true,
  })) as { id: number };
  await page.goto(`/games/${gameId}`);
  await expect(page.getByRole('heading', { name: title, exact: true })).toBeVisible();
  await expect(page.locator('#sidebar').getByRole('link', { name: 'Library', exact: true })).toHaveAttribute(
    'aria-current',
    'location',
  );
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await page.getByRole('dialog').getByLabel('Monitored', { exact: true }).uncheck();
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Unmonitored', { exact: true })).toBeVisible();
  const roots = (await authorized(request, 'root-folders')) as { id: number; path: string }[];
  const root = roots.find((item) => item.id === rootId)!;
  const bytes = Buffer.from('Ludus synthetic test file; no game content.');
  const filename = `${title} (Europe).nes`;
  await writeFile(join(root.path, filename), bytes);
  const sha1 = createHash('sha1').update(bytes).digest('hex');
  await page.goto('/settings/dat');
  await page.getByLabel('Platform', { exact: true }).selectOption(String(platformId));
  await page.getByLabel('DAT file', { exact: true }).setInputFiles({
    name: `${title}.dat`,
    mimeType: 'application/xml',
    buffer: Buffer.from(
      `<datafile><header><name>${title}</name></header><game name="${title}"><rom name="${filename}" size="${bytes.length}" sha1="${sha1}"/></game></datafile>`,
    ),
  });
  await page.getByRole('button', { name: 'Import', exact: true }).click();
  await expect(page.getByRole('cell', { name: title, exact: true })).toBeVisible();
  await page.goto('/');
  await page.getByRole('button', { name: 'Scan library', exact: true }).click();
  await page.getByRole('dialog').getByLabel('Root Folder', { exact: true }).selectOption(String(rootId));
  await page
    .getByRole('dialog')
    .getByLabel('Platform scope', { exact: true })
    .selectOption(String(platformId));
  await page.getByRole('button', { name: 'Preview scan', exact: true }).click();
  await expect(page.getByText('Preview ready', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Apply changes', exact: true }).click();
  await expect(page.getByText('Applied', { exact: true })).toBeVisible();
  await page.getByText('Close', { exact: true }).click();
  await page.goto(`/games/${gameId}`);
  await expect(page.getByText('Verified good dump [!]', { exact: true })).toBeVisible();
  await page.getByText('Show checksums', { exact: true }).click();
  await expect(page.getByText(sha1, { exact: true })).toBeVisible();
  const downloadEvent = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download', exact: true }).click();
  const download = await downloadEvent;
  expect(download.url()).toContain('/api/v1/media/content?token=');
  expect(download.url()).not.toContain(key);
  expect(await readFile((await download.path())!)).toEqual(bytes);
  await page.screenshot({ path: info.outputPath('game-desktop.png'), fullPage: true });
  await page.getByRole('button', { name: 'Interactive search', exact: true }).click();
  await page.getByRole('button', { name: 'Search releases', exact: true }).click();
  await expect(page.getByText('No releases found', { exact: true })).toBeVisible();
  const collectionSearch = page.getByLabel('Search games', { exact: true });
  await collectionSearch.fill(title);
  await collectionSearch.press('Enter');
  await expect(page).toHaveURL((url) => url.pathname === '/' && url.searchParams.get('query') === title);
  await page.goto('/?status=available&page=2');
  await page.getByLabel('Search games', { exact: true }).fill(title);
  await expect(page).toHaveURL(
    (url) => url.searchParams.get('status') === 'available' && !url.searchParams.has('page'),
  );
  await expect(page.getByRole('heading', { name: title, exact: true })).toBeVisible();
  await page.screenshot({ path: info.outputPath('library-desktop.png'), fullPage: true });
  await page.getByRole('button', { name: 'View', exact: true }).click();
  await page.getByRole('button', { name: 'Table', exact: true }).click();
  await expect(page.getByRole('cell', { name: title, exact: true })).toBeVisible();
  for (const path of [
    '/activity',
    '/activity/history',
    '/activity/blocklist',
    '/settings/media',
    '/settings/profiles',
    '/settings/formats',
    '/settings/indexers',
    '/settings/clients',
    '/settings/metadata',
    '/settings/connect',
    '/settings/ui',
    '/settings/general',
    '/system',
    '/system/tasks',
    '/system/backups',
    '/system/logs',
  ]) {
    await page.goto(path);
    await expect(page.locator('h1')).toBeVisible();
    await expect(page.getByText('Loading…', { exact: true })).toHaveCount(0);
    await expect(page.getByRole('alert')).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), path).toBeTruthy();
  }
  await page.goto('/settings/profiles');
  await page.screenshot({ path: info.outputPath('profiles-desktop.png'), fullPage: true });
  expect(errors).toEqual([]);
});

test('search results, grouped files and administration layouts at desktop and phone widths', async ({
  page,
  request,
}, info) => {
  await signIn(page);
  const sample = {
    title: 'Orbit',
    provider: 'Igdb',
    externalId: '42',
    year: 1996,
    developer: 'Demo Studio',
    genres: ['Adventure'],
    description: 'Eine Forschungsreise durch das Sonnensystem.',
    coverRelativePath: null,
  };
  const created = await authorized(request, 'games', 'POST', {
    title: title + ' Orbit',
    platformId,
    rootFolderId: rootId,
    qualityProfileId: profileId,
    monitored: true,
  });
  try {
    const detail = await authorized(request, 'games/' + created.id);
    await page.route('**/api/v1/metadata/search?*', (route) =>
      route.fulfill({ json: [sample, { ...sample, title: 'Orbit II', externalId: '43' }] }),
    );
    await page.route('**/api/v1/games/' + created.id, (route) =>
      route.fulfill({
        json: {
          ...detail,
          ...sample,
          status: 'Available',
          releaseYear: sample.year,
          files: ['Base', 'Update', 'Dlc'].map((contentKind, index) => ({
            id: index + 1,
            originalFileName: contentKind + '.rom',
            relativePath: 'Orbit/' + contentKind + '.rom',
            contentKind,
            missing: false,
            role: 'Rom',
            score: 100,
            verificationStatus: index ? 'Unverified' : 'VerifiedGoodDump',
            discNumber: index ? null : 1,
            size: 32768,
            regions: ['Europe'],
            languages: ['de'],
            importedAtUtc: '2026-01-01T12:00:00Z',
            crc32: 'B6C13F22',
          })),
        },
      }),
    );
    await page.route('**/api/v1/activity/queue', (route) =>
      route.fulfill({
        json: [
          {
            id: 41,
            gameId: created.id,
            releaseTitle: 'Orbit (Europe)',
            status: 'Importing',
            size: 1024,
            downloadedBytes: 1024,
            speedBytesPerSecond: 0,
            etaSeconds: null,
          },
        ],
      }),
    );
    for (const width of [2560, 1440, 390]) {
      await page.setViewportSize({ width, height: width === 2560 ? 1298 : 900 });
      const main = page.getByRole('main');
      await page.goto('/add');
      await page.getByLabel('Platform', { exact: true }).selectOption(String(platformId));
      await page.getByLabel('Search game titles').fill('Orbit');
      const results = main.locator('article');
      await expect(results).toHaveCount(2);
      const first = (await results.first().boundingBox())!;
      expect((await results.last().boundingBox())!.y).toBeGreaterThanOrEqual(first.y + first.height);
      await page.screenshot({ path: info.outputPath('add-' + width + '.png'), animations: 'disabled' });
      await results.first().getByRole('button', { name: 'Add', exact: true }).click();
      await expect(page.getByRole('dialog').getByLabel('Title', { exact: true })).toHaveValue('Orbit');
      await expect(page.getByRole('dialog').getByText(sample.description)).toBeVisible();
      await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
      await page.goto('/games/' + created.id);
      await expect(main.getByRole('heading', { name: 'Orbit', exact: true })).toBeVisible();
      await expect(main.getByText(sample.description)).toBeVisible();
      await expect(main.getByText('Base.rom', { exact: true })).toBeVisible();
      await main.locator('summary').filter({ hasText: 'Updates (1)' }).click();
      await expect(main.getByText('Update.rom', { exact: true })).toBeVisible();
      await expect(main.getByText('Dlc.rom', { exact: true })).toBeHidden();
      await page.screenshot({ path: info.outputPath('detail-' + width + '.png'), animations: 'disabled' });
      await main.getByRole('button', { name: 'Metadata', exact: true }).click();
      const menu = await main.locator('#game-metadata').boundingBox();
      expect(menu!.x).toBeGreaterThanOrEqual(0);
      expect(menu!.x + menu!.width).toBeLessThanOrEqual(width + 1);
      await main.getByRole('button', { name: 'Link metadata' }).click();
      await expect(page.getByRole('dialog')).toBeVisible();
      await page.keyboard.press('Escape');
      await main.getByRole('button', { name: 'Game history' }).click();
      await expect(main.getByRole('heading', { name: 'Game history' })).toBeVisible();
      await page.goto('/activity');
      await expect(main.getByRole('progressbar')).toBeVisible();
      await expect(main.getByRole('button', { name: 'Remove download' })).toBeDisabled();
      const refresh = page.waitForResponse((response) => response.url().endsWith('/activity/queue'));
      await main.getByRole('button', { name: 'Refresh' }).click();
      await refresh;
      await page.screenshot({ path: info.outputPath('queue-' + width + '.png'), animations: 'disabled' });
      await page.goto('/settings');
      await expect(main.getByRole('link')).toHaveCount(10);
      await page.screenshot({ path: info.outputPath('settings-' + width + '.png'), animations: 'disabled' });
      await main.getByRole('link', { name: /Media management/ }).click();
      await expect(main.getByRole('heading', { name: 'Root Folders' })).toBeVisible();
      await page.goto('/system');
      await expect(main.getByRole('heading', { name: 'System information' })).toBeVisible();
      await page.screenshot({ path: info.outputPath('system-' + width + '.png'), animations: 'disabled' });
      expect(await main.evaluate((el) => el.scrollWidth === el.clientWidth)).toBe(true);
    }
  } finally {
    await authorized(request, 'games/' + created.id, 'DELETE');
  }
});

test('backup download/import and API key rotation preserve a usable browser session', async ({
  page,
  request,
}) => {
  await signIn(page);
  await page.goto('/system/backups');
  const before = (await authorized(request, 'system/backups')) as { id: number }[];
  await page.getByRole('button', { name: 'Create backup', exact: true }).click();
  await expect(page.getByText('Backup created.', { exact: true })).toBeVisible();
  const after = (await authorized(request, 'system/backups')) as { id: number }[];
  const created = after.find((item) => !before.some((old) => old.id === item.id))!;
  expect(created).toBeDefined();
  const downloadPromise = page.waitForEvent('download');
  await page.locator(`a[href="/api/v1/system/backups/${created.id}/download"]`).click();
  const download = await downloadPromise;
  const zipPath = (await download.path())!;
  expect((await readFile(zipPath)).subarray(0, 2).toString()).toBe('PK');
  await page.getByLabel('Import Ludus backup (max. 9 GiB)', { exact: true }).setInputFiles(zipPath);
  await page.getByRole('button', { name: 'Import', exact: true }).click();
  await expect(page.getByText('Backup imported and validated.', { exact: true })).toBeVisible();
  await page.goto('/settings/general');
  await page.getByRole('button', { name: 'Reset API key', exact: true }).click();
  const rotatedResponse = page.waitForResponse(
    (response) => response.url().endsWith('/auth/api-key/reset') && response.request().method() === 'POST',
  );
  await page.getByRole('dialog').getByRole('button', { name: 'Confirm', exact: true }).click();
  const rotated = await rotatedResponse;
  expect(rotated.ok()).toBeTruthy();
  key = (await rotated.json()).apiKey;
  if (directory) await writeFile(join(directory, 'e2e-api-key'), key, { mode: 0o600 });
  await expect(page.getByRole('form', { name: 'Sign in', exact: true })).toBeVisible();
  await signIn(page);
  const diagnosticsPromise = page.waitForEvent('download');
  await page.goto('/system/logs');
  await page.getByRole('link', { name: 'Diagnostics ZIP', exact: true }).click();
  expect((await diagnosticsPromise).suggestedFilename()).toMatch(/^ludus-diagnostics-.*\.zip$/);
});

test('configuration writes and responsive navigation', async ({ page }, info) => {
  await signIn(page);
  await page.goto('/settings/formats');
  await page.getByRole('button', { name: 'Add format', exact: true }).click();
  await page.getByRole('dialog').getByLabel('Name', { exact: true }).fill(`${title} Europe`);
  await page.getByRole('dialog').getByLabel('Value', { exact: true }).fill('Europe');
  await page.getByRole('dialog').getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByRole('cell', { name: `${title} Europe`, exact: true })).toBeVisible();
  await page.goto('/settings/profiles');
  await page.getByRole('button', { name: 'Add profile', exact: true }).click();
  await page.getByRole('dialog').getByLabel('Name', { exact: true }).fill(`${title} Quality`);
  await page.getByRole('dialog').getByLabel('Platform', { exact: true }).selectOption(String(platformId));
  await page.getByRole('dialog').getByRole('button', { name: 'Add format', exact: true }).click();
  await page
    .getByRole('dialog')
    .getByLabel('Format', { exact: true })
    .selectOption({ label: `${title} Europe` });
  await page.getByRole('dialog').getByLabel('Score', { exact: true }).fill('100');
  await page.getByRole('dialog').getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByRole('heading', { name: `${title} Quality`, exact: true })).toBeVisible();
  await page.goto('/settings/general');
  await page.getByLabel('Instance name', { exact: true }).fill(title);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Settings saved.', { exact: true })).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Instance name', { exact: true })).toHaveValue(title);
  const header = page.getByRole('banner');
  await expect(page.locator('html')).toHaveAttribute('lang', 'en');
  await expect(page.getByRole('heading', { name: 'Settings', exact: true })).toBeVisible();
  await expect(header.getByRole('button', { name: 'Account menu', exact: true })).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  const openNavigation = page.getByRole('button', { name: 'Open navigation', exact: true });
  await openNavigation.click();
  await page.keyboard.press('Escape');
  await expect(openNavigation).toBeFocused();
  await page.getByRole('button', { name: 'Open navigation', exact: true }).click();
  await page
    .getByRole('navigation', { name: 'Main navigation' })
    .getByRole('link', { name: 'Library', exact: true })
    .click();
  await expect(page.getByRole('heading', { name: 'Library', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'View', exact: true }).click();
  await page.getByRole('button', { name: 'Posters', exact: true }).click();
  await expect(page.locator('#sidebar')).toHaveAttribute('aria-hidden', 'true');
  await page.getByRole('button', { name: 'Open navigation', exact: true }).click();
  await page
    .getByRole('navigation', { name: 'Main navigation' })
    .getByRole('link', { name: 'Library', exact: true })
    .click();
  await expect(page.locator('#sidebar')).toHaveAttribute('aria-hidden', 'true');
  await page.screenshot({
    path: info.outputPath('library-mobile.png'),
    fullPage: true,
    animations: 'disabled',
  });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
  await page.goto('/settings/profiles');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
  await page.screenshot({
    path: info.outputPath('settings-mobile.png'),
    fullPage: true,
    animations: 'disabled',
  });
  const storage = await page.evaluate(() => ({ ...localStorage }));
  expect(Object.keys(storage)).toEqual(['ludus.view']);
});

test('security changes end the old session and forms login uses the updated configuration', async ({
  page,
  request,
}) => {
  const original = await authorized(request, 'auth/security');
  const password = `Test-${Date.now()}-secret`;
  try {
    await signIn(page);
    await page.goto('/settings/general');
    await page.getByLabel('Authentication method', { exact: true }).selectOption('Forms');
    await page.getByLabel('Username', { exact: true }).fill(administrator);
    await page.getByLabel('Password', { exact: true }).fill(password);
    const confirmation = page.getByLabel('Password confirmation', { exact: true });
    const save = page.getByRole('button', { name: 'Save security settings', exact: true });
    await confirmation.fill('Different-test-password');
    await save.click();
    await expect(confirmation).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await confirmation.fill(password);
    await save.click();
    await page.getByRole('dialog').getByRole('button', { name: 'Confirm', exact: true }).click();
    await expect(page.getByRole('form', { name: 'Sign in', exact: true })).toBeVisible();
    await page.getByLabel('Username', { exact: true }).fill(administrator);
    await page.getByLabel('Password', { exact: true }).fill(password);
    await Promise.all([
      page.waitForResponse(
        (response) => response.url().includes('/hubs/activity/negotiate?') && response.ok(),
      ),
      page.getByRole('button', { name: 'Sign in', exact: true }).click(),
    ]);
    await expect(page.getByRole('heading', { name: 'Settings', exact: true })).toBeVisible();
  } finally {
    await authorized(request, 'auth/security', 'PUT', {
      ...original,
      username: administrator,
      authenticationMethod: 'Forms',
      password: administratorPassword,
    });
  }
});

test('library empty states, filters, views and pagination on desktop and mobile', async ({
  page,
  request,
}, info) => {
  // Keep the empty-state check repeatable on a reused isolated test instance.
  const listRoute = '**/api/v1/games?*';
  await page.route(listRoute, (route) =>
    route.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 48 } }),
  );
  await signIn(page);
  const empty = page.locator('.library-empty');
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await expect(empty.getByRole('heading', { name: 'Your library is empty' })).toBeVisible();
    await expect(empty.getByRole('link', { name: 'Add game' })).toHaveAttribute('href', '/add');
    await empty.getByRole('button', { name: 'Scan library' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
    await expect(page.getByRole('button', { name: 'Next' })).toHaveCount(0);
  }
  await page.unroute(listRoute);
  const prefix = `Raster ${Date.now()}`;
  const ids: number[] = [];
  try {
    for (let i = 1; i <= 49; i++) {
      const game = await authorized(request, 'games', 'POST', {
        title: `${prefix} · ${String(i).padStart(2, '0')}`,
        platformId,
        rootFolderId: rootId,
        qualityProfileId: profileId,
        monitored: i % 2 === 1,
      });
      ids.push(game.id);
    }
    for (const width of [2560, 1440, 390]) {
      await page.setViewportSize({ width, height: width === 2560 ? 1298 : 900 });
      await page.goto('/?' + new URLSearchParams({ query: prefix }));
      const toolbar = page.getByRole('group', { name: 'Library actions' });
      const filters = page.getByRole('dialog', { name: 'Advanced filters' });
      await toolbar.getByRole('button', { name: 'View', exact: true }).click();
      await toolbar.getByRole('button', { name: 'Posters', exact: true }).click();
      await expect(page.locator('.game-card')).toHaveCount(48);
      await toolbar.getByRole('button', { name: 'Options' }).click();
      const options = page.getByRole('dialog');
      await options.getByLabel('Poster size').selectOption('large');
      await options.getByLabel('Title', { exact: true }).uncheck();
      await options.getByRole('button', { name: 'Done' }).click();
      await expect(page.locator('.poster-size-large')).toBeVisible();
      await expect(page.locator('.game-card h2')).toHaveCount(0);
      await toolbar.getByRole('button', { name: 'Options' }).click();
      await options.getByLabel('Title', { exact: true }).check();
      await options.getByLabel('Poster size').selectOption('medium');
      await options.getByRole('button', { name: 'Done' }).click();
      await toolbar.getByRole('button', { name: 'Sort' }).click();
      await toolbar.getByRole('button', { name: 'Title', exact: true }).click();
      await expect(page.locator('.game-card h2').first()).toHaveText(prefix + ' · 49');
      await page.getByRole('button', { name: 'Next' }).click();
      await expect(page.locator('.game-card h2')).toHaveText(prefix + ' · 01');
      await toolbar.getByRole('button', { name: 'Sort' }).click();
      await toolbar.getByRole('button', { name: 'Title', exact: true }).click();
      await expect(page.locator('.game-card h2').first()).toHaveText(prefix + ' · 01');
      await toolbar.getByRole('button', { name: 'View', exact: true }).click();
      await toolbar.getByRole('button', { name: 'Overview', exact: true }).click();
      await expect(page.locator('.library-overview > a')).toHaveCount(48);
      await toolbar.getByRole('button', { name: 'View', exact: true }).click();
      await toolbar.getByRole('button', { name: 'Posters', exact: true }).click();
      expect((await toolbar.boundingBox())?.y).toBe(60);
      await page.screenshot({ path: info.outputPath('library-posters-' + width + '.png') });
      await page.getByRole('button', { name: 'Next' }).click();
      await expect(page.locator('.game-card')).toHaveCount(1);
      await expect(page.locator('.game-card h2')).toHaveText(prefix + ' · 49');
      await page.getByRole('button', { name: 'Previous', exact: true }).click();
      await expect(page.locator('.game-card')).toHaveCount(48);
      await toolbar.getByRole('button', { name: 'Filters', exact: true }).click();
      const filterTrigger = toolbar.getByRole('button', { name: 'Filters', exact: true });
      const menuBox = (await page.locator('#lib-filter').boundingBox())!;
      const triggerBox = (await filterTrigger.boundingBox())!;
      expect(Math.abs(menuBox.x + menuBox.width - triggerBox.x - triggerBox.width)).toBeLessThanOrEqual(1);
      expect(menuBox.x).toBeGreaterThanOrEqual(0);
      expect(menuBox.y + menuBox.height).toBeLessThanOrEqual(page.viewportSize()!.height);
      await page.screenshot({ path: info.outputPath('library-filter-' + width + '.png') });
      await toolbar.getByRole('button', { name: 'Monitored', exact: true }).click();
      await expect(page.locator('.game-card')).toHaveCount(25);
      await filterTrigger.click();
      await toolbar.getByRole('button', { name: 'Advanced filters…' }).click();
      await filters.getByLabel('Platform', { exact: true }).selectOption(String(platformId));
      await filters.getByLabel('Root Folder', { exact: true }).selectOption(String(rootId));
      await filters.getByLabel('Status', { exact: true }).selectOption('unmonitored');
      await filters.getByLabel('Filter name').fill('My ROMs');
      await filters.getByRole('button', { name: 'Save filter' }).click();
      await expect(page.locator('.game-card')).toHaveCount(24);
      await toolbar.getByRole('button', { name: 'Filters', exact: true }).click();
      await toolbar.getByRole('button', { name: 'All games', exact: true }).click();
      await expect(page.locator('.game-card')).toHaveCount(48);
      await page.reload();
      await toolbar.getByRole('button', { name: 'Filters', exact: true }).click();
      await toolbar.getByRole('button', { name: 'My ROMs', exact: true }).click();
      await expect(page.locator('.game-card')).toHaveCount(24);
      await toolbar.getByRole('button', { name: 'Filters', exact: true }).click();
      await toolbar.getByRole('button', { name: 'Advanced filters…' }).click();
      await filters.getByRole('button', { name: 'Remove filter My ROMs' }).click();
      await filters.getByLabel('Verification', { exact: true }).selectOption('VerifiedGoodDump');
      await filters.getByRole('button', { name: 'Apply' }).click();
      await expect(filters).toBeHidden();
      await expect(empty.getByRole('heading', { name: 'No matching games' })).toBeVisible();
      await empty.getByRole('button', { name: 'Reset filters' }).click();
      await expect(page.getByLabel('Search games')).toHaveValue('');
      await expect(page).toHaveURL((url) => !url.search);
      await page.getByLabel('Search games').fill(prefix);
      await expect(page.locator('.game-card').first()).toContainText(prefix);
      await toolbar.getByRole('button', { name: 'View', exact: true }).click();
      await toolbar.getByRole('button', { name: 'Table', exact: true }).click();
      await expect(page.locator('.library-table tbody tr')).toHaveCount(48);
      await toolbar.getByRole('button', { name: 'Options' }).click();
      await options.getByLabel('Year').uncheck();
      await options.getByRole('button', { name: 'Done' }).click();
      await expect(page.getByRole('columnheader', { name: 'Year' })).toHaveCount(0);
      expect(
        (await page.locator('.library-table tbody tr').first().boundingBox())!.height,
      ).toBeLessThanOrEqual(48);
      expect(await page.getByRole('main').evaluate((el) => el.scrollWidth === el.clientWidth)).toBe(true);
      await page.getByRole('button', { name: 'Next' }).click();
      await expect(page.locator('.library-table tbody tr')).toHaveCount(1);
      await page.getByRole('button', { name: 'Previous', exact: true }).click();
      await expect(page.locator('.library-table tbody tr')).toHaveCount(48);
      await page.screenshot({ path: info.outputPath(`library-table-${width}.png`) });
    }
  } finally {
    for (const id of ids) await authorized(request, `games/${id}`, 'DELETE');
  }
});

test('settings tiles, contextual navigation and aligned fields', async ({ page, request }, info) => {
  await signIn(page);
  const wordmark = page.getByRole('link', { name: 'Ludus home', exact: true });
  await expect(wordmark).toHaveText('ludus');
  await expect(wordmark.locator('svg')).toHaveCount(0);
  const fontLoaded = await wordmark.evaluate(async () => {
    const fonts = await document.fonts.load('800 27px "Ludus Wordmark"', 'ludus');
    return fonts.some((font) => font.status === 'loaded');
  });
  expect(fontLoaded).toBe(true);
  const wordmarkPath = join(directory!, 'config', 'wordmark.png');
  const png = Buffer.from(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=',
    'base64',
  );
  await writeFile(wordmarkPath, png, { flag: 'wx' });
  try {
    expect((await request.get('/api/v1/settings/wordmark')).status()).toBe(401);
    await page.reload();
    await expect(wordmark.locator('img')).toBeVisible();
    await expect(wordmark.locator('img')).toHaveJSProperty('naturalWidth', 1);
  } finally {
    await unlink(wordmarkPath);
  }
  await page.goto('/add');
  await expect(page.locator('.add-search')).toBeVisible();
  await expect(page.locator('.add-page .compact-empty')).toHaveCount(0);
  await page.setViewportSize({ width: 1546, height: 911 });
  const nav = page.getByRole('navigation', { name: 'Main navigation' });
  await expect(nav.getByRole('link', { name: 'History', exact: true })).toHaveCount(0);
  await nav.getByRole('link', { name: 'Activity', exact: true }).click();
  await nav.getByRole('link', { name: 'History', exact: true }).click();
  await expect(page).toHaveURL(/activity\/history$/);
  await nav.getByRole('link', { name: 'Blocklist', exact: true }).click();
  await expect(page).toHaveURL(/activity\/blocklist$/);
  await nav.getByRole('link', { name: 'Settings', exact: true }).click();
  await nav.getByRole('link', { name: 'Indexers', exact: true }).click();
  await expect(page.getByRole('heading', { level: 2, name: /^(Indexers|Selection & RSS)$/ })).toHaveText([
    'Indexers',
    'Selection & RSS',
  ]);
  const add = page.getByRole('button', { name: 'Add', exact: true });
  await expect(add).toBeVisible();
  expect(await add.boundingBox()).toMatchObject({ x: 240, width: 290, height: 74 });
  await page.screenshot({ path: info.outputPath('indexers-desktop.png') });
  await add.click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'Manage' }).click();
  await expect(page.getByRole('button', { name: 'Cards' })).toBeVisible();
  const prowlarr = page
    .locator('.settings-section')
    .filter({ has: page.getByRole('heading', { name: 'Prowlarr', exact: true }) });
  await expect(prowlarr.getByRole('button', { name: 'Sync now' })).toBeDisabled();
  await prowlarr.getByRole('button', { name: 'Configure' }).click();
  const prowlarrDialog = page.getByRole('dialog', { name: 'Prowlarr sync' });
  await prowlarrDialog.getByLabel('Prowlarr URL', { exact: true }).fill('http://127.0.0.1:9696');
  await prowlarrDialog.getByLabel('Prowlarr API key', { exact: true }).fill('test-only-api-key');
  await prowlarrDialog.getByRole('checkbox', { name: 'Sync automatically every 15 minutes' }).uncheck();
  await prowlarrDialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(prowlarr.getByRole('button', { name: 'Sync now' })).toBeEnabled();
  await authorized(request, 'settings/prowlarr', 'PUT', {
    baseUrl: 'http://127.0.0.1:9696',
    apiKey: '',
    enabled: false,
  });
  await nav.getByRole('link', { name: 'Download clients', exact: true }).click();
  await expect(
    page.getByRole('heading', {
      level: 2,
      name: /^(Download clients|Completed Download Handling|Remote Path Mappings)$/,
    }),
  ).toHaveText(['Download clients', 'Completed Download Handling', 'Remote Path Mappings']);
  await test.step('media management order, defaults and storage units', async () => {
    await nav.getByRole('link', { name: 'Media management', exact: true }).click();
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { level: 2 })).toHaveText([
      'Game Naming',
      'Folders',
      'Importing',
      'File Management',
      'Permissions',
      'Root Folders',
      'Platforms',
    ]);
    await expect(main.getByLabel('Rename game files', { exact: true })).not.toBeChecked();
    await expect(main.getByLabel('Use hardlinks instead of copying', { exact: true })).toBeChecked();
    await expect(main.getByText(/Super Mario World \(1990\)\/Super Mario World \(USA\)\.sfc/)).toBeVisible();
    await expect(main.getByLabel('Folder permissions (octal)', { exact: true })).toHaveValue('0755');
    await expect(main.getByLabel('File permissions (octal)', { exact: true })).toHaveValue('0644');

    const freeSpace = main.getByLabel('Minimum free space (MiB)', { exact: true });
    const cleanup = main.getByLabel('Recycling bin cleanup (days)', { exact: true });
    await expect(freeSpace).toHaveValue('100');
    await expect(cleanup).toHaveValue('7');
    await page.screenshot({ path: info.outputPath('media-management-desktop.png'), fullPage: true });
    await freeSpace.fill('125.5');
    await cleanup.fill('14');
    await main.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page.getByText('Settings saved.', { exact: true })).toBeVisible();
    expect(await authorized(request, 'settings')).toMatchObject({
      minimumFreeSpaceBytes: 125.5 * 1024 ** 2,
      recyclingRetentionDays: 14,
    });
    await page.reload();
    await expect(freeSpace).toHaveValue('125.5');
    await expect(cleanup).toHaveValue('14');
  });
  await nav.getByRole('link', { name: 'General & security' }).click();
  await expect(page.getByRole('main').getByRole('heading', { level: 2 })).toHaveText([
    'Host',
    'Security',
    'Proxy',
    'Logging',
    'Updates',
    'Scheduled Tasks',
    'Backups',
  ]);
  await expect(page.getByLabel('Bind address', { exact: true })).toHaveAttribute('readonly', '');
  await expect(page.getByLabel('Port number', { exact: true })).toHaveValue(
    new URL(process.env.LUDUS_E2E_URL ?? 'http://127.0.0.1:8080').port,
  );
  await expect(page.getByLabel('URL base', { exact: true })).toHaveValue('');
  await expect(page.getByLabel('Password', { exact: true })).toHaveValue('');
  await expect(page.getByLabel('Password confirmation', { exact: true })).toHaveValue('');
  await expect(page.getByLabel('API Key', { exact: true })).toHaveValue('');
  await expect(page.getByLabel('Folder', { exact: true })).toHaveValue(/Backups[\\/]scheduled$/);
  const field = page.getByLabel('Instance name', { exact: true });
  const fieldLabel = page.getByText('Instance name', { exact: true });
  await expect(field).toBeVisible();
  expect(await field.boundingBox()).toMatchObject({ x: 500, width: 380, height: 35 });
  expect(await fieldLabel.boundingBox()).toMatchObject({ x: 230, width: 250 });
  await expect(page.getByRole('button', { name: 'No changes' })).toBeDisabled();
  await page.screenshot({ path: info.outputPath('general-desktop.png') });
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(wordmark).toBeVisible();
  const mobileLabel = (await fieldLabel.boundingBox())!;
  const mobileField = (await field.boundingBox())!;
  expect(mobileField.x).toBe(mobileLabel.x);
  expect(mobileField.y).toBeGreaterThanOrEqual(mobileLabel.y + mobileLabel.height);
  expect(mobileField.x + mobileField.width).toBeLessThanOrEqual(390);
  await page.screenshot({ path: info.outputPath('general-mobile.png') });
  await test.step('qBittorrent field order, draft test and saved options', () =>
    verifyQBittorrentEditor(page, request, info));
});

async function verifyQBittorrentEditor(page: Page, request: APIRequestContext, info: TestInfo) {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto('/settings/clients');
  const clients = page.locator('.settings-section').filter({
    has: page.getByRole('heading', { name: 'Download clients', exact: true }),
  });
  await clients.getByRole('button', { name: 'Add', exact: true }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'qBittorrent', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Add download client · qBittorrent' });
  await expect(dialog.locator('.field > label')).toHaveText([
    'Name',
    'Enable',
    'Host',
    'Port',
    'Use SSL',
    'URL base',
    'API Key',
    'Username',
    'Password',
    'Category',
    'Initial state',
    'Sequential order',
    'First and last first',
    'Client priority',
    'Post-import tag',
    'Remove completed jobs',
    'Remove failed jobs',
  ]);
  await expect(dialog.locator('.dialog-actions button')).toHaveText(['Test', 'Cancel', 'Save']);
  await expect(dialog.getByLabel('Name', { exact: true })).toHaveValue('qBittorrent');
  await expect(dialog.getByLabel('Category')).toHaveValue('ludus');
  await page.screenshot({ path: info.outputPath('qbittorrent-desktop.png'), animations: 'disabled' });
  await page.setViewportSize({ width: 390, height: 740 });
  await expect(dialog).toHaveCSS('background-color', 'rgb(40, 40, 40)');
  await page.screenshot({ path: info.outputPath('qbittorrent-mobile.png'), animations: 'disabled' });
  await dialog.getByLabel('Host').fill('::1');
  await dialog.getByLabel('Port', { exact: true }).fill('443');
  await dialog.getByLabel('Use SSL').check();
  await dialog.getByLabel('URL base').fill('/qbittorrent');
  await dialog.getByLabel('Initial state').selectOption('Paused');
  await dialog.getByLabel('Sequential order').check();
  await dialog.getByLabel('First and last first').check();

  const configuration = {
    kind: 'QBittorrent',
    baseUrl: 'https://[::1]/qbittorrent',
    qBittorrentStartPaused: true,
    qBittorrentSequentialOrder: true,
    qBittorrentFirstAndLastFirst: true,
  };
  await page.route('**/api/v1/download-clients/test', (route) => route.fulfill({ json: { success: true } }));
  const [draft] = await Promise.all([
    page.waitForRequest((request) => request.url().endsWith('/api/v1/download-clients/test')),
    dialog.getByRole('button', { name: 'Test', exact: true }).click(),
  ]);
  expect(draft.postDataJSON()).toMatchObject({ configuration });
  await expect(dialog.getByRole('status')).toHaveText('Connection test succeeded.');
  const [saved] = await Promise.all([
    page.waitForResponse(
      (response) =>
        response.url().endsWith('/api/v1/download-clients') && response.request().method() === 'POST',
    ),
    dialog.getByRole('button', { name: 'Save', exact: true }).click(),
  ]);
  expect(saved.ok()).toBe(true);
  const { id } = (await saved.json()) as { id: number };
  try {
    await expect(dialog).toHaveCount(0);
    await page.getByRole('button', { name: 'Edit: qBittorrent', exact: true }).click();
    const edit = page.getByRole('dialog', { name: 'Edit download client · qBittorrent' });
    await expect(edit.getByLabel('Host')).toHaveValue('[::1]');
    await expect(edit.getByLabel('Port', { exact: true })).toHaveValue('443');
    await expect(edit.getByLabel('URL base')).toHaveValue('/qbittorrent');
    await expect(edit.getByLabel('Initial state')).toHaveValue('Paused');
    await expect(edit.getByLabel('Sequential order')).toBeChecked();
    await expect(edit.getByLabel('First and last first')).toBeChecked();
  } finally {
    await authorized(request, `download-clients/${id}`, 'DELETE');
  }
}

test('UI settings save date formats and use a fixed dark color scheme', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'light' });
  await signIn(page);
  await page.goto('/settings/ui');
  await expect(page.locator('html')).toHaveCSS('color-scheme', 'dark');
  await expect(page.locator('.settings-section > h2')).toHaveText(['Date display']);
  const toolbar = page.locator('.settings-toolbar');
  await expect(toolbar.getByRole('button')).toHaveCount(1);
  await expect(toolbar.getByRole('button', { name: 'No changes' })).toBeDisabled();
  const dates = page.locator('section.settings-section').filter({
    has: page.getByRole('heading', { name: 'Date display', exact: true }),
  });
  await dates.getByLabel('Short date format', { exact: true }).selectOption('yyyy-MM-dd');
  await expect(dates.getByText(/2026-11-23/)).toBeVisible();

  const [saved] = await Promise.all([
    page.waitForResponse(
      (response) => response.url().endsWith('/api/v1/settings') && response.request().method() === 'PUT',
    ),
    toolbar.getByRole('button', { name: 'Save', exact: true }).click(),
  ]);
  expect(saved.ok()).toBe(true);
  expect(saved.request().postDataJSON()).toMatchObject({
    shortDateFormat: 'yyyy-MM-dd',
  });
  expect(saved.request().postDataJSON()).not.toHaveProperty('theme');
  await expect(toolbar.getByRole('button', { name: 'No changes' })).toBeDisabled();
});
