// Scripted smoke flow in headless Chromium against the real API, web client and Mailpit.
//   WEB_URL (http://localhost:4200)  MAILPIT_URL (http://127.0.0.1:8025)  SHOTS (folder for screenshots)
//   DEMO_URL (http://localhost:5090), DEMO_TARGET_URL (the same as the Worker sees it) and PRO_PLAN_COMMAND (a shell command that moves the organization {slug} to the Pro plan of
//   the test database; plans cannot be changed through the API yet). SINK_SECRET_COMMAND restarts DemoTarget with the signing secret that
//   it finds in the environment variable SINK_SECRET. Needs API, Worker and DemoTarget.
import { mkdirSync } from 'node:fs';
import { execSync } from 'node:child_process';
import { join } from 'node:path';
import { chromium } from 'playwright';

const WEB = process.env.WEB_URL ?? 'http://localhost:4200';
const MAILPIT = process.env.MAILPIT_URL ?? 'http://127.0.0.1:8025';
const SHOTS = process.env.SHOTS ?? 'e2e/screenshots';
const DEMO = process.env.DEMO_URL ?? 'http://localhost:5090';
// How the Worker reaches the same demo target. Different when it runs in a container.
const TARGET = process.env.DEMO_TARGET_URL ?? DEMO;
const PRO_PLAN = process.env.PRO_PLAN_COMMAND;
const SINK_SECRET = process.env.SINK_SECRET_COMMAND;
const PASSWORD = 'Change_Me-1234!';
const id = Date.now().toString(36);
const alice = `alice-${id}@example.com`;
const bob = `bob-${id}@example.com`;
mkdirSync(SHOTS, { recursive: true });

const check = (condition, message) => {
  if (!condition) throw new Error(`FAILED: ${message}`);
  console.log(`ok  ${message}`);
};

async function link(address, path) {
  for (let i = 0; i < 100; i++) {
    const found = await (await fetch(`${MAILPIT}/api/v1/search?query=${encodeURIComponent(`to:${address}`)}`)).json();
    for (const { ID } of found.messages ?? []) {
      const { Text } = await (await fetch(`${MAILPIT}/api/v1/message/${ID}`)).json();
      const match = new RegExp(`https?://\\S+?(${path}#token=[\\w-]+)`).exec(Text);
      if (match) return match[1];
    }
    await new Promise((r) => setTimeout(r, 100));
  }
  throw new Error(`No ${path} email for ${address}`);
}

const browser = await chromium.launch();
const problems = [];
let step = 0;
let current;

async function person() {
  const context = await browser.newContext({ viewport: { width: 1100, height: 760 } });
  return { context, page: await tab(context) };
}

async function tab(context) {
  const page = await context.newPage();
  page.on('pageerror', (e) => problems.push(`page error: ${e.message}`));
  // Failed requests are part of the flow (401 on the first restore). Everything else on the console is not.
  page.on('console', (m) => m.type() === 'error' && !/Failed to load resource/.test(m.text()) && problems.push(m.text()));
  page.on('request', (r) => {
    const url = new URL(r.url());
    if (url.origin !== new URL(WEB).origin && url.protocol.startsWith('http')) problems.push(`foreign request: ${url.origin}`);
  });
  return page;
}

const shot = (page, name) => page.screenshot({ path: join(SHOTS, `${String(++step).padStart(2, '0')}-${name}.png`) });
const fill = (page, name, value) => page.fill(`[formControlName=${name}]`, value);
const click = (page, name, exact = true) => page.getByRole('button', { name, exact }).click();
const menuItem = (page, name) => page.getByRole('menuitem', { name }).click();

async function register(page, name, email) {
  await fill(page, 'displayName', name);
  await fill(page, 'email', email);
  await fill(page, 'password', PASSWORD);
  await shot(page, `register-${name.toLowerCase()}`);
  await click(page, 'Create account');
  await page.getByText('Check your inbox').waitFor();
}

async function confirm(page, email) {
  await page.goto(WEB + (await link(email, '/auth/confirm-email')));
  await page.getByText('Your email address is confirmed').waitFor();
  check(!page.url().includes('token'), `the address bar does not contain the token (${email})`);
}

async function signIn(page, email) {
  await fill(page, 'email', email);
  await fill(page, 'password', PASSWORD);
  await click(page, 'Sign in');
}

async function signOut(page) {
  await page.getByTestId('user-menu').click();
  await menuItem(page, 'Sign out');
  await page.waitForURL('**/auth/login');
}

try {
  // Alice registers, confirms and signs in.
  const a = await person();
  current = a.page;
  await a.page.goto(`${WEB}/profile`);
  await a.page.waitForURL('**/auth/login?returnUrl=%2Fprofile');
  check(true, 'a protected page leads to the sign-in with a return URL');
  await a.page.getByRole('link', { name: 'Create an account' }).click();
  await register(a.page, 'Alice', alice);
  await shot(a.page, 'check-inbox');

  await a.page.goto(`${WEB}/auth/login`);
  await signIn(a.page, alice);
  await a.page.getByText('not confirmed yet').waitFor();
  check(await a.page.getByTestId('resend').isVisible(), 'an unconfirmed account is offered a new link');
  await confirm(a.page, alice);
  await shot(a.page, 'confirmed');
  await a.page.getByRole('link', { name: 'Sign in' }).click();
  await signIn(a.page, alice);
  await a.page.getByText('Create your first organization').waitFor();
  await shot(a.page, 'first-organization');

  const cookie = (await a.context.cookies(`${WEB}/api/v1/auth/refresh`)).find((c) => c.name === 'pingra_rt');
  check(cookie?.httpOnly && cookie.secure && cookie.sameSite === 'Strict' && cookie.path === '/api/v1/auth', 'cookie attributes');
  const stored = await a.page.evaluate(() => JSON.stringify([{ ...localStorage }, { ...sessionStorage }, document.cookie]));
  check(!/eyJ|pingra_rt/.test(stored), 'no token in storage or readable cookies');

  // Organization, reload on deep links.
  await fill(a.page, 'name', `Acme ${id}`);
  await click(a.page, 'Create organization');
  await a.page.waitForURL(`**/o/acme-${id}/overview`);
  await a.page.getByText('Plan: Free').waitFor();
  await shot(a.page, 'overview');
  for (const page of ['members', 'invitations', 'settings', 'overview']) {
    await a.page.goto(`${WEB}/o/acme-${id}/${page}`);
    await a.page.reload();
    await a.page.locator('main h1').waitFor();
    check(new URL(a.page.url()).pathname === `/o/acme-${id}/${page}`, `reload (F5) stays signed in on ${page}`);
  }
  await a.page.goto(`${WEB}/profile`);
  await a.page.reload();
  await a.page.getByText(`Signed in as ${alice}`).waitFor();
  check(a.page.url().endsWith('/profile'), 'reload stays on the profile');
  await shot(a.page, 'profile');

  // Monitors: create with a secret header, reload, edit, pause, resume, plan limit, delete.
  const monitors = `${WEB}/o/acme-${id}/monitors`;
  const secret = `smoke-header-value-${id}`;
  const answers = [];
  a.page.on('response', async (r) => {
    if (r.url().includes('/monitors')) answers.push(await r.text().catch(() => ''));
  });
  const row = (name) => a.page.locator('.rows li').filter({ has: a.page.getByRole('link', { name, exact: true }) });
  const newMonitor = async (name) => {
    await a.page.goto(`${monitors}/new`);
    await fill(a.page, 'name', name);
    await fill(a.page, 'url', `${TARGET}/ok`);
  };

  await a.page.goto(`${WEB}/o/acme-${id}/overview`);
  await a.page.getByRole('link', { name: 'Monitors', exact: true }).click();
  await a.page.getByText('There are no monitors yet.').waitFor();
  await a.page.getByText('0 of 5 monitors').waitFor();
  await shot(a.page, 'monitors-empty');
  await a.page.getByRole('link', { name: 'New monitor' }).click();
  await fill(a.page, 'name', 'Checkout');
  await fill(a.page, 'url', `${TARGET}/ok`);
  await a.page.locator('mat-select[formControlName=intervalSeconds]').click();
  check((await a.page.getByRole('option').first().textContent()).trim() === '5 minutes', 'only intervals of the plan are offered');
  await a.page.keyboard.press('Escape');
  await fill(a.page, 'expectedStatus', '2xx');
  await a.page.locator('[formControlName=expectedStatus]').blur();
  await a.page.getByText('This does not have the right format.').waitFor();
  await fill(a.page, 'expectedStatus', '301, 200-204');
  check(true, 'the expected status is checked while typing');
  await click(a.page, 'Add header');
  await a.page.locator('app-headers-editor [formControlName=name]').fill('X-Token');
  await a.page.getByLabel('Secret').check();
  await a.page.locator('app-headers-editor [formControlName=value]').fill(secret);
  await shot(a.page, 'monitor-new');
  await click(a.page, 'Save');
  await a.page.getByRole('heading', { name: 'Checkout' }).waitFor();
  await a.page.reload();
  await a.page.getByRole('heading', { name: 'Checkout' }).waitFor();
  await a.page.getByText('200-204,301').waitFor();
  check((await a.page.getByText('••••••').count()) === 1, 'the secret header is masked after a reload');
  await shot(a.page, 'monitor-detail');

  await a.page.getByRole('link', { name: 'Edit' }).click();
  await a.page.getByText('leave empty to keep').waitFor();
  check((await a.page.locator('app-headers-editor [formControlName=value]').inputValue()) === '', 'the form does not know the secret');
  await fill(a.page, 'name', 'Checkout 2');
  await shot(a.page, 'monitor-edit');
  await click(a.page, 'Save');
  await a.page.getByRole('heading', { name: 'Checkout 2' }).waitFor();
  check((await a.page.getByText('••••••').count()) === 1, 'the secret header survives an edit without a value');
  await click(a.page, 'Pause');
  await a.page.getByText('Paused', { exact: true }).waitFor();
  await click(a.page, 'Resume');
  await a.page.getByRole('button', { name: 'Pause', exact: true }).waitFor();
  check(true, 'pause and resume');

  for (const path of ['not-a-uuid', `${new URL(a.page.url()).pathname.split('/').at(-1)}/other`]) {
    await a.page.goto(`${monitors}/${path}`);
    await a.page.waitForFunction(() => document.title.startsWith('Not found'));
  }
  check(true, 'a path that is no monitor id is not found');

  for (const n of [2, 3, 4, 5]) {
    await newMonitor(`Monitor ${n}`);
    await click(a.page, 'Save');
    await a.page.getByRole('heading', { name: `Monitor ${n}` }).waitFor();
  }
  await newMonitor('One too many');
  await click(a.page, 'Save');
  await a.page.getByText('Your plan allows 5 monitors and 5 are in use.').waitFor();
  check(true, 'the plan limit is explained with the usage');
  await shot(a.page, 'monitor-limit');

  await a.page.goto(`${monitors}?search=monitor`);
  await row('Monitor 2').waitFor();
  check((await a.page.locator('.rows li').count()) === 4, 'the search comes from the address');
  await a.page.goto(monitors);
  await a.page.getByText('5 of 5 monitors').waitFor();
  await shot(a.page, 'monitors');
  check((await a.page.getByRole('search').boundingBox()).height < 200, 'the filters need little space');
  await row('Monitor 5').getByRole('button', { name: 'Delete Monitor 5' }).click();
  await click(a.page, 'Delete');
  await a.page.getByText('4 of 5 monitors').waitFor();
  check((await row('Monitor 5').count()) === 0, 'delete after a confirmation');
  await a.page.setViewportSize({ width: 390, height: 780 });
  await shot(a.page, 'monitors-mobile');
  const listOverflow = await a.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  await a.page.goto(`${monitors}/new`);
  await a.page.locator('[formControlName=url]').waitFor();
  await shot(a.page, 'monitor-new-mobile');
  const formOverflow = await a.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  check(listOverflow <= 0 && formOverflow <= 0, 'monitors: no horizontal scrolling on a phone');
  await a.page.setViewportSize({ width: 1100, height: 760 });
  await a.page.goto(`${WEB}/o/acme-${id}/overview`);
  await a.page.getByText('4 of 5 monitors used.').waitFor();
  await shot(a.page, 'overview-counts');
  check(answers.length > 15 && !answers.join().includes(secret), `no answer contains the secret (${answers.length} answers)`);

  // The origin rule: another server needs the secret again, another path does not.
  const edit = async (name) => {
    await a.page.goto(monitors);
    await row(name).getByRole('link', { name: `Edit ${name}` }).click();
    await a.page.locator('app-headers-editor [formControlName=value]').waitFor();
  };
  const other = new URL(TARGET);
  other.port = String(Number(other.port) + 1);
  await edit('Checkout 2');
  await fill(a.page, 'url', `${TARGET}/ok?path=only`);
  check(await a.page.getByText('leave empty to keep').isVisible(), 'another path keeps the stored secret');
  await fill(a.page, 'url', `${other.origin}/ok`);
  await a.page.getByText('The address leads to another server.').waitFor();
  await click(a.page, 'Save');
  await a.page.getByText('Enter the value of the secret header.').waitFor();
  check(a.page.url().endsWith('/edit'), 'another server is not saved without the secret');
  await shot(a.page, 'origin-rule');
  await a.page.locator('app-headers-editor [formControlName=value]').fill(secret);
  await click(a.page, 'Save');
  await a.page.getByRole('heading', { name: 'Checkout 2' }).waitFor();
  check((await a.page.getByText('••••••').count()) === 1, 'another server is saved with the secret, which stays masked');

  // The demo: a monitor fails and recovers.
  if (!PRO_PLAN) throw new Error('PRO_PLAN_COMMAND is not set');
  execSync(PRO_PLAN.replaceAll('{slug}', `acme-${id}`), { stdio: 'ignore' });
  const control = (action) => fetch(`${DEMO}/control/${action}`, { method: 'POST' });

  // Alert channels: an email to Alice, and a webhook to the demo target, which needs the signing secret.
  if (!SINK_SECRET) throw new Error('SINK_SECRET_COMMAND is not set');
  const until = async (what, probe, seconds = 60) => {
    for (const end = Date.now() + seconds * 1000; Date.now() < end; await new Promise((r) => setTimeout(r, 500))) {
      if (await probe()) return;
    }
    throw new Error(`FAILED: ${what}`);
  };
  const sink = async () => (await fetch(`${DEMO}/webhook-sink`)).json();
  const received = async (event) => (await sink()).deliveries.filter((d) => d.event === event);
  const subjects = async () => {
    const found = await (await fetch(`${MAILPIT}/api/v1/search?query=${encodeURIComponent(`to:${alice}`)}`)).json();
    return (found.messages ?? []).map((m) => m.Subject);
  };
  const dialog = a.page.locator('mat-dialog-container');
  await a.page.getByRole('link', { name: 'Channels' }).click();
  await click(a.page, 'New channel');
  await dialog.locator('[formControlName=name]').fill('Mail');
  await dialog.locator('[formControlName=target]').fill(bob);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await dialog.getByText('Only confirmed members of this organization can receive alerts.').waitFor();
  await dialog.locator('[formControlName=target]').fill(alice);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await dialog.waitFor({ state: 'detached' });
  check(true, 'an email channel takes the address of a member, and of nobody else');
  await click(a.page, 'New channel');
  await dialog.locator('mat-select[formControlName=type]').click();
  await a.page.getByRole('option', { name: 'Webhook', exact: true }).click();
  await dialog.locator('[formControlName=name]').fill('Hook');
  await dialog.locator('[formControlName=target]').fill(`${TARGET}/webhook-sink?token=in-the-url`);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await dialog.getByText('This secret is shown only once.').waitFor();
  const signing = await dialog.locator('input').inputValue();
  check(/^[\w-]{43}$/.test(signing), 'the signing secret is shown');
  await click(a.page, 'I have stored it');
  await dialog.waitFor({ state: 'detached' });
  await a.page.reload();
  await a.page.getByText('/…').first().waitFor();
  const seen = answers.filter((text) => text.includes(signing)).length;
  check(seen === 1 && !(await a.page.content()).includes(signing), 'the signing secret is in one answer only, and gone after that');
  check(!(await a.page.content()).includes('in-the-url') && !answers.join().includes('in-the-url'), 'the URL is never shown again');
  await shot(a.page, 'channels');
  execSync(SINK_SECRET, { stdio: 'ignore', env: { ...process.env, SINK_SECRET: signing } });
  await until('DemoTarget is back', () => fetch(`${DEMO}/control/state`).then((r) => r.ok, () => false));
  await a.page.getByRole('button', { name: 'Send test to Hook' }).click();
  await a.page.getByText(/Last test .*Delivered/).waitFor({ timeout: 60_000 });
  check((await received('Test'))[0]?.signatureValid === true, 'a test message arrives with a valid signature');
  await a.page.getByRole('button', { name: 'Send test to Mail' }).click();
  await until('the test email', async () => (await subjects()).includes('[Pingra] Test message'));
  check(true, 'a test email arrives');

  await control('recover');
  await newMonitor('Demo');
  await a.page.locator('mat-select[formControlName=intervalSeconds]').click();
  await a.page.getByRole('option', { name: '30 seconds', exact: true }).click();
  await fill(a.page, 'failureThreshold', '2');
  await fill(a.page, 'recoveryThreshold', '2');
  await click(a.page, 'Save');
  await a.page.getByRole('heading', { name: 'Demo' }).waitFor();
  const badge = (state) => a.page.locator('app-monitor-badges').getByText(state, { exact: true }).waitFor({ timeout: 60_000 });
  const results = () => a.page.locator('app-results-table tbody tr').count();
  const checkNow = async () => {
    await a.page.waitForTimeout(10_500);
    await click(a.page, 'Check now');
    await a.page.getByText('A check was requested.').waitFor();
  };
  await badge('Up');
  check(true, 'the Worker checks a new monitor, and the open page shows it without a reload');
  await shot(a.page, 'demo-up');
  await control('fail');
  await checkNow();
  await a.page.locator('app-results-table').getByText('UnexpectedStatus').first().waitFor({ timeout: 60_000 });
  await click(a.page, 'Check now');
  await a.page.getByText('Please wait ten seconds between two requested checks.').waitFor();
  check(true, 'check now is limited, and the refusal is explained');
  await checkNow();
  await badge('Down');
  await a.page.getByText('UnexpectedStatus, 503').waitFor();
  check((await results()) >= 3, 'after the failure threshold the monitor is Down');
  const chart = await a.page.locator('app-response-chart canvas').evaluate((c) => {
    const pixels = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
    return { label: c.getAttribute('aria-label'), drawn: pixels.some((v, i) => i % 4 === 3 && v > 0) };
  });
  check(chart.drawn && /Response times of the last \d+ checks: .* [2-9] failed/.test(chart.label), 'the chart is drawn and described');
  await a.page.screenshot({ path: join(SHOTS, `${String(++step).padStart(2, '0')}-demo-down.png`), fullPage: true });
  await a.page.getByText('This monitor is down.').waitFor();
  await until('the email about the incident', async () => (await subjects()).includes('[Pingra] Demo is DOWN'));
  await until('the webhook about the incident', async () => (await received('Opened')).some((d) => d.signatureValid && d.answeredWith === 204));
  check(true, 'the incident opens: a banner, an email and a signed webhook');
  await a.page.getByRole('link', { name: 'Show the incident' }).click();
  await a.page.getByText('Incident of').waitFor();
  check((await a.page.locator('app-delivery-table').getByText('Delivered.').count()) === 2, 'the incident shows what happened to both messages');
  await shot(a.page, 'incident');
  await a.page.goBack();
  await badge('Down');

  // The receiver fails once, so the next message is repeated.
  await fetch(`${DEMO}/control/sink-fail?count=1`, { method: 'POST' });
  await control('recover');
  await checkNow();
  await checkNow();
  await badge('Up');
  await until('the first attempt', async () => (await received('Resolved')).some((d) => d.answeredWith === 500));
  await until('the repeat', async () => (await received('Resolved')).some((d) => d.answeredWith === 204), 90);
  const [failed, repeated] = [(await received('Resolved')).find((d) => d.answeredWith === 500), (await received('Resolved')).find((d) => d.answeredWith === 204)];
  check(failed.deliveryId === repeated.deliveryId && repeated.signatureValid, 'a failed message is repeated with the same id');
  await until('the email about the recovery', async () => (await subjects()).some((s) => s.startsWith('[Pingra] Demo is back UP after ')));
  check((await a.page.getByText('This monitor is down.').count()) === 0, 'the banner is gone');
  const opened = (await received('Opened')).length;
  check(opened === 1, 'one message for each event and channel');
  check(true, 'after the recovery threshold it is Up again');
  await a.page.setViewportSize({ width: 390, height: 780 });
  await shot(a.page, 'demo-mobile');
  const detailOverflow = await a.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  check(detailOverflow <= 0, 'results: no horizontal scrolling of the page on a phone');
  await a.page.setViewportSize({ width: 1100, height: 760 });
  await a.page.goto(monitors);
  await row('Demo').getByText(/Last checked: .* ms/).waitFor();
  check((await row('Demo').getByText('never').count()) === 0, 'the list shows the last check');
  check(!answers.join().includes(secret), 'still no answer contains the secret');

  // The API is not reachable during the restore.
  await a.page.route('**/api/v1/auth/refresh', (r) => r.abort());
  await a.page.goto(`${WEB}/o/acme-${id}/members`);
  await a.page.getByText('You are not signed out').waitFor();
  await shot(a.page, 'unavailable');
  await a.page.unroute('**/api/v1/auth/refresh');
  await click(a.page, 'Try again');
  await a.page.waitForURL(`**/o/acme-${id}/members`);
  check(true, 'a network error keeps the session and returns to the same page');

  // Invite Bob, who has no account yet.
  await a.page.getByRole('link', { name: 'Invitations' }).click();
  await fill(a.page, 'email', bob);
  await click(a.page, 'Invite');
  await a.page.getByText(`An invitation was sent to ${bob}`).waitFor();
  await a.page.locator('.rows').getByText(bob).waitFor();
  await shot(a.page, 'invitations');

  const b = await person();
  current = b.page;
  await b.page.goto(WEB + (await link(bob, '/invitations/accept')));
  await b.page.getByText(`You were invited to Acme ${id} as Member (for b***@example.com).`).waitFor();
  check(!b.page.url().includes('token'), 'the invitation token is not in the address bar');
  await shot(b.page, 'invitation-signed-out');
  await b.page.getByRole('link', { name: 'Create account' }).click();
  await register(b.page, 'Bob', bob);
  await confirm(b.page, bob);
  await b.page.getByRole('link', { name: 'Sign in' }).click();
  await signIn(b.page, bob);
  await b.page.waitForURL('**/invitations/accept');
  await b.page.getByText(`You are signed in as ${bob}.`).waitFor();
  check(true, 'the invitation continues after registration, confirmation and sign-in');
  await shot(b.page, 'invitation-signed-in');
  await click(b.page, 'Accept invitation');
  await b.page.waitForURL(`**/o/acme-${id}/overview`);
  check((await b.page.evaluate(() => Object.keys({ ...sessionStorage }).join())) === '', 'the invitation token was removed after use');

  // Bob is a Member: no invitations, no settings, no remove.
  await b.page.getByRole('link', { name: 'Members' }).click();
  await b.page.getByText(alice).waitFor();
  check((await b.page.getByRole('link', { name: 'Settings' }).count()) === 0, 'a Member sees no settings');
  check((await b.page.getByRole('button', { name: /^Remove/ }).count()) === 0, 'a Member cannot remove anybody');
  await shot(b.page, 'members-as-member');
  await b.page.goto(`${WEB}/o/does-not-exist/members`);
  await b.page.getByText('Organization not available').waitFor();
  check(true, 'an unknown organization is shown as gone');

  // Alice removes him while his page is open.
  current = a.page;
  await a.page.getByRole('link', { name: 'Members' }).click();
  await a.page.getByText(bob).waitFor();
  await shot(a.page, 'members-as-owner');

  // Two tabs: parallel reloads, then sign-out in one of them.
  const second = await tab(a.context);
  await second.goto(`${WEB}/o/acme-${id}/overview`);
  await second.getByText('Plan: Pro').waitFor();
  for (let i = 0; i < 5; i++) {
    await Promise.all([a.page.reload(), second.reload()]);
    await Promise.all([a.page.getByText(bob).waitFor(), second.getByText('Plan: Pro').waitFor()]);
  }
  check(true, 'two tabs reloading at the same moment stay signed in (5 times)');
  await a.page.getByTestId('user-menu').click();
  await a.page.getByRole('menuitemradio', { name: 'Theme: dark' }).click();
  await a.page.getByRole('menu').waitFor({ state: 'detached' });
  await shot(a.page, 'dark');
  await a.page.setViewportSize({ width: 390, height: 780 });
  await shot(a.page, 'dark-mobile');
  const overflow = await a.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  check(overflow <= 0, 'no horizontal scrolling on a phone');
  await a.page.setViewportSize({ width: 1100, height: 760 });

  await signOut(a.page);
  current = second;
  await second.waitForURL('**/auth/login');
  await second.getByText('You signed out in another tab.').waitFor();
  await shot(second, 'signed-out-in-other-tab');
  check(true, 'signing out in one tab signs out the other one');
  await second.goto(`${WEB}/o/acme-${id}/members`);
  await second.waitForURL(/auth\/login/);
  check(true, 'after the sign-out a reload does not bring the session back');

  // Keyboard only: sign in without touching the mouse.
  await second.locator('[formControlName=email]').focus();
  await second.keyboard.type(alice);
  await second.keyboard.press('Tab');
  await second.keyboard.type(PASSWORD);
  await second.keyboard.press('Enter');
  await second.waitForURL(`**/o/acme-${id}/members`);
  check(true, 'sign-in with the keyboard only, back to the requested page');
  await signOut(second);

  // Bob signs out, too.
  current = b.page;
  await b.page.goto(`${WEB}/`);
  await b.page.waitForURL(`**/o/acme-${id}/overview`);
  await signOut(b.page);
  await shot(b.page, 'signed-out');

  check(problems.length === 0, `no page errors, console errors or foreign requests ${problems.join(' | ')}`);
  console.log(`\nSMOKE OK, ${step} screenshots in ${SHOTS}`);
} catch (error) {
  await current?.screenshot({ path: join(SHOTS, 'failure.png') }).catch(() => undefined);
  console.error(`${error.message}\nurl: ${current?.url()}\n${problems.join('\n')}`);
  process.exitCode = 1;
} finally {
  await browser.close();
}
