// Optional real-browser test. Only drives the fresh loopback server this script starts.
const { chromium } = require('playwright-core');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const { resolve, join } = require('node:path');
const { tmpdir } = require('node:os');
const { mkdtempSync, mkdirSync, existsSync, unlinkSync, rmdirSync } = require('node:fs');
const { setupOperator, loginOperator } = require('./OperatorTest.cjs');

let stage = 'initialization';
function check(ok) { if (!ok) throw new Error('Station check failed'); }

async function run() {
  const exe = resolve(process.argv[2]);
  const root = resolve(__dirname, '../artifacts');
  mkdirSync(root, { recursive: true });
  const dir = mkdtempSync(join(root, 'station-browser-'));
  console.log('Browser screenshots:', dir);
  const work = mkdtempSync(join(tmpdir(), 'yorikado-browser-'));
  let server, browser;
  function start(port) {
    server = spawn(exe, ['--port', port, '--data-dir', work], {
      windowsHide: true, cwd: work, stdio: ['ignore', 'pipe', 'ignore']
    });
    let output = '';
    return new Promise((ok, fail) => {
      const timer = setTimeout(() => fail(new Error('No loopback URL')), 15000);
      server.on('error', () => { clearTimeout(timer); fail(new Error('Server error')); });
      server.on('exit', () => { clearTimeout(timer); fail(new Error('Server exited')); });
      server.stdout.on('data', chunk => {
        output += chunk;
        const match = output.match(/^YORIKADO_URL=(http:\/\/127\.0\.0\.1:\d+)\r?\n/m);
        if (match) { clearTimeout(timer); ok(match[1]); }
      });
    });

  }
  async function stop() {
    if (server?.pid && server.exitCode === null && server.signalCode === null) {
      const stopped = once(server, 'close');
      server.kill();
      await stopped;
    }
  }

  try {
    stage = 'operator setup';
    const password = await setupOperator(exe, work);
    stage = 'server and browser startup';
    const url = await start('0');
    browser = await chromium.launch({ channel: 'chrome', headless: true });
    const ctx = await browser.newContext({ viewport: { width: 1586, height: 992 }, locale: 'ru-RU' });
    ctx.setDefaultTimeout(11000);
    let errors = 0;
    ctx.on('page', p => p.on('pageerror', () => { errors++; }));
    const desk = await ctx.newPage();
    const denied = async () => {
      const response = await ctx.request.get(url + '/api/desk/07', { maxRedirects: 0 });
      check(response.status() === 401);
      await response.dispose();
    };
    const snap = async (page, name) => {
      await page.evaluate(() => document.fonts.ready);
      check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth
        && !document.querySelector('#password')?.value && !document.querySelector('#issued-code')?.textContent.trim()
        && !document.querySelector('#code')?.value));
      await page.screenshot({
        path: join(dir, name + '.png'), fullPage: !['outside-mobile', 'shift-mobile'].includes(name),
        style: '#code::placeholder { opacity: 0 !important; } #code, #issued-code, #password { color: transparent !important; }'
      });
    };
    stage = 'operator sign-in';
    await denied();
    await desk.goto(url);
    await desk.waitForURL(url + '/login');
    await desk.waitForSelector('#password');
    await snap(desk, 'operator-login');
    await desk.locator('#password').fill('invalid-' + password);
    await desk.locator('#password').press('Enter');
    await desk.waitForSelector('#feedback:not(:empty)');
    check(await desk.locator('#password').inputValue() === '');
    await denied();
    await loginOperator(desk, url, password);
    await desk.waitForSelector('#duration');
    const guestPage = ctx.waitForEvent('page');
    await desk.getByRole('link', { name: 'Открыть станцию' }).click();
    const preview = await guestPage;
    await preview.waitForSelector('#free');
    check(preview.url() === url + '/station/07');
    await preview.close();

    // A real guest must not share the operator's browser profile.
    const guest = await browser.newContext({ viewport: { width: 1586, height: 992 }, locale: 'ru-RU' });
    guest.setDefaultTimeout(11000);
    const station = await guest.newPage();
    station.on('pageerror', () => { errors++; });
    await station.goto(url + '/station/07');
    await station.waitForSelector('#free');
    check((await guest.request.get(url + '/api/desk/07')).status() === 401);
    await desk.waitForSelector('#connection.online');
    await snap(desk, 'desk-free');
    console.log('PASS wrong password rejected and cleared, operator signed in, guest profile denied desk API');
    stage = 'denied command while authenticated';
    await desk.route('**/api/desk/07/commands',
      route => route.fulfill({ status: 403, body: '' }), { times: 1 });
    await desk.locator('#apply').click();
    await desk.waitForSelector('#feedback:not(:empty)');
    check(desk.url() === url + '/' && await desk.locator('#sign-out').isEnabled());
    check((await (await ctx.request.get(url + '/api/desk/07')).json()).status === 'free');
    console.log('PASS rejected command kept desk signed in and station free');

    stage = 'issue and redeem';
    check(await desk.locator('[name=minutes]:checked').inputValue() === '60');
    await desk.locator('#apply').click();
    await desk.waitForSelector('#issued-code');
    const code = await desk.locator('#issued-code').textContent();
    check(/^\d{6}$/.test(code));
    await station.locator('#code').fill('0'.repeat(6));
    await station.locator('#apply').click();
    await station.waitForSelector('#feedback:not(:empty)');
    await station.locator('#code').fill(code);
    await station.locator('#apply').click();
    await station.waitForSelector('#active');
    await desk.waitForSelector('#active');
    check(await desk.locator('[name=minutes]:checked').inputValue() === '30');
    console.log('PASS issue 60, reject wrong code, redeem and synchronize');

    stage = 'lost extension reply';
    const read = async () => (await guest.request.get(url + '/api/stations/07')).json();
    const before = await read();
    // Simulate a commit whose response never reached the operator.
    const keys = [];
    let intercepted = false;
    const commands = '**/api/desk/07/commands';
    await desk.route(commands, async route => {
      try {
        keys.push(route.request().postDataJSON().operationId);
        if (keys.length === 1) {
          const accepted = await route.fetch();
          intercepted = accepted.status() === 200;
          await accepted.dispose();
          await route.abort();
        } else {
          await route.continue();
        }
      } catch {
        intercepted = false;
        await route.abort().catch(() => {});
      }
    });
    await desk.locator('#apply').click();
    await desk.getByText('Добавлено 30 мин', { exact: false }).waitFor();
    await desk.unroute(commands);
    check(intercepted && keys.length === 2 && keys[0] && keys[0] === keys[1]);
    const after = await read();
    check(Date.parse(after.endsAtUtc) - Date.parse(before.endsAtUtc) === 1800000);
    check(after.revision === before.revision + 1);
    console.log('PASS dropped reply, retry with same operation ID, exactly +30 min');
    stage = 'reload and offline recovery';
    await station.reload();
    await station.waitForSelector('#active');
    await desk.reload();
    await desk.waitForSelector('#active');
    const deadline = await station.locator('[data-deadline]').textContent();
    check(deadline && deadline === await desk.locator('[data-deadline]').textContent());
    await snap(desk, 'desk-active');
    await snap(station, 'station-active');
    await Promise.all([ctx.setOffline(true), guest.setOffline(true)]);
    await desk.waitForSelector('#connection.offline');
    check(await desk.locator('#apply').isDisabled());
    check(await desk.locator('#end').isDisabled());
    await Promise.all([ctx.setOffline(false), guest.setOffline(false)]);
    await desk.waitForSelector('#connection.online');
    await station.waitForSelector('#connection.online');
    check((await read()).endsAtUtc === after.endsAtUtc);
    console.log('PASS refresh, offline controls and reconnect with the same deadline');

    stage = 'restart and operator session invalidation';
    await stop();
    await Promise.all([desk, station].map(page => page.waitForSelector('#connection.offline')));
    check(await start(new URL(url).port) === url);
    // Neither tab is reloaded by the test. The station reconnects while the desk loses access.
    await Promise.all([desk.waitForURL(url + '/login'), station.waitForSelector('#connection.online')]);
    await desk.waitForSelector('#password');
    await denied();
    const restored = await read();
    check(restored.endsAtUtc === after.endsAtUtc);
    check(restored.sessionId === after.sessionId);
    check(restored.revision === after.revision);
    check(await station.locator('[data-deadline]').textContent() === deadline);
    stage = 'operator reauthentication';
    await loginOperator(desk, url, password);
    await desk.waitForSelector('#active');
    check(await desk.locator('[data-deadline]').textContent() === deadline);
    const resumed = await (await ctx.request.get(url + '/api/desk/07')).json();
    check(resumed.endsAtUtc === after.endsAtUtc && resumed.sessionId === after.sessionId);
    console.log('PASS station reconnected, desk required sign-in, same session and deadline');

    stage = 'end and cancel visit';
    await desk.locator('#end').click();
    await desk.locator('#cancel').click();
    check((await read()).status === 'active');
    await desk.locator('#end').click();
    await desk.locator('#confirm').click();
    await station.waitForSelector('#free');
    await desk.waitForSelector('#duration:not(.extend)');
    await snap(desk, 'desk-history');
    const quality = await desk.evaluate(() => {
      const metrics = {};
      for (const selector of ['h1', 'h2', 'header', 'fieldset', '#apply', '.log']) {
        const node = document.querySelector(selector);
        const style = getComputedStyle(node);
        const {x, y, width, height} = node.getBoundingClientRect();
        metrics[selector] = [style.fontFamily, style.fontSize, style.backgroundColor, x, y, width, height];
      }
      return metrics;
    });
    console.log('Desktop metrics:', JSON.stringify(quality));
    check(await desk.locator('#events li').count() === 4);
    stage = 'responsive views and unused ticket';
    for (const [width, height] of [[1280,720],[390,844],[320,640]]) {
      await desk.setViewportSize({ width, height });
      await snap(desk, 'desk-' + width);
    }
    await station.setViewportSize({ width: 390, height: 844 });
    await desk.locator('#apply').click();
    await station.waitForSelector('#code');
    await snap(station, 'station-code-mobile');
    await desk.locator('#end').click();
    await desk.locator('#confirm').click();
    await station.waitForSelector('#free');
    console.log('PASS cancel dialog, end on both screens, revoke unused code, desktop and mobile layouts');
    stage = 'single-station snapshots and simultaneous rate edits';
    await desk.waitForSelector('#phase.free');
    const operations = async () => (await ctx.request.get(url + '/api/desk/07/operations')).json();
    const recorded = await operations();
    check(recorded.length === 3 && recorded.map(row => row.amountKopecks).join() === '18000,9000,18000');
    await desk.locator('#open-operations').click();
    await desk.locator('#operations-list li').nth(2).waitFor();
    await snap(desk, 'operations-mobile');
    await desk.locator('#close-operations').click();
    const secondDesk = await ctx.newPage();
    await secondDesk.goto(url);
    await secondDesk.waitForSelector('#phase.free');
    const changeRate = async value => {
      await secondDesk.locator('#edit-tariff').click();
      await secondDesk.locator('#hourly-price').fill(value);
      await secondDesk.locator('#save-tariff').click();
      await secondDesk.locator('#tariff-dialog').waitFor({ state: 'hidden' });
    };
    await desk.locator('#edit-tariff').click();
    await desk.locator('#hourly-price').fill('12,345');
    await desk.locator('#save-tariff').click();
    await desk.waitForSelector('#rate-error:not(:empty)');
    await changeRate('220,50');
    await desk.waitForSelector('#save-tariff:disabled');
    await desk.locator('#cancel-tariff').click();
    await desk.waitForSelector('#quote[data-kopecks="22050"]');
    stage = 'command sent before a concurrent price change';
    const beforeDenial = await read();
    let changed = false;
    await desk.route(commands, async route => {
      try {
        check(route.request().postDataJSON().tariffRevision === 2);
        await changeRate('240,01');
        changed = true;
        await route.continue();
      } catch {
        await route.abort().catch(() => {});
      }
    }, { times: 1 });
    const deniedPrice = desk.waitForResponse(response => response.url().endsWith('/api/desk/07/commands') &&
      response.status() === 409);
    await desk.locator('#apply').click();
    await deniedPrice;
    await desk.waitForSelector('#quote[data-kopecks="24001"]');
    check(changed && (await read()).revision === beforeDenial.revision);
    check(JSON.stringify(await operations()) === JSON.stringify(recorded));
    check(await desk.locator('#apply').isEnabled());
    console.log('PASS single station, invalid price, stale editor, stale confirmation rejected and refresh without extra records');

    stage = 'unassigned history and shift with a concurrent issue';
    check((await guest.request.get(url + '/api/desk/shift')).status() === 401);
    check(!('shiftRevision' in await read()));
    await desk.locator('#open-shift').click();
    await desk.locator('#shift-period').selectOption('0');
    await desk.waitForSelector('#shift-report[data-status=outside] #shift-total[data-kopecks="45000"]');
    await desk.locator('#shift-detail summary').click();
    check(await desk.locator('#shift-entries li').count() === 3);
    await snap(desk, 'outside-mobile');
    await desk.locator('#shift-detail summary').click();
    await desk.locator('#start-shift').click();
    await desk.waitForSelector('#shift-total[data-kopecks="0"]');
    await desk.locator('#end-shift').click();
    await desk.locator('#cancel-shift').click();
    await desk.locator('#end-shift').click();
    await secondDesk.waitForSelector('#quote[data-kopecks="24001"]');
    await secondDesk.locator('#apply').click();
    await secondDesk.waitForSelector('#issued-code');
    const changedShift = desk.waitForResponse(response => response.url().endsWith('/api/desk/shift') &&
        response.request().method() === 'POST' && response.status() === 409);
    await desk.locator('#confirm-shift').click();
    await changedShift;
    await desk.waitForSelector('#shift-report[data-status=open] #shift-total[data-kopecks="24001"]');
    await desk.waitForSelector('#shift-message:not(:empty)');
    await secondDesk.locator('#end').click();
    await secondDesk.locator('#confirm').click();
    await desk.waitForSelector('#phase.free');
    await desk.waitForFunction(() => !document.querySelector('#issued-code').textContent.trim());
    console.log('PASS guest denied shift view, 45000 outside, concurrent issue blocked stale close and refreshed total');

    stage = 'lost close response and mobile shift report';
    let closed = false;
    await desk.route('**/api/desk/shift', async route => {
      if (route.request().method() !== 'POST') return route.continue();
      try {
        const accepted = await route.fetch();
        closed = accepted.status() === 200;
        await accepted.dispose();
      } finally { await route.abort().catch(() => {}); }
    });
    await desk.locator('#end-shift').click();
    await desk.locator('#confirm-shift').click();
    await desk.waitForSelector('#retry-shift');
    await desk.unroute('**/api/desk/shift');
    await desk.locator('#retry-shift').click();
    await desk.waitForSelector('#shift-report[data-status=closed] #shift-total[data-kopecks="24001"]');
    const shiftView = await (await ctx.request.get(url + '/api/desk/shift')).json();
    check(closed && shiftView.revision === 2 && shiftView.activeNumber === null && shiftView.report.count === 1);
    check(shiftView.report.rows.length === 2 && shiftView.report.entries[0].amountKopecks === 24001);
    check(await desk.locator('#shift-dialog').evaluate(el => el.scrollWidth <= el.clientWidth));
    await snap(desk, 'shift-mobile');
    await desk.setViewportSize({ width: 1280, height: 720 });
    await desk.locator('#start-shift').click();
    await desk.waitForSelector('#shift-report[data-status=open] #shift-total[data-kopecks="0"]');
    await desk.locator('#shift-period').selectOption('1');
    await desk.waitForSelector('#shift-report[data-status=closed] #shift-total[data-kopecks="24001"]');
    check(await desk.locator('#end-shift').isHidden() && await desk.locator('#start-shift').isHidden());
    await desk.locator('#shift-period').selectOption('2');
    await desk.waitForSelector('#shift-report[data-status=open] #shift-total[data-kopecks="0"]');
    await desk.locator('#end-shift').click();
    await desk.locator('#confirm-shift').click();
    await desk.waitForSelector('#shift-report[data-status=closed] #shift-total[data-kopecks="0"]');
    await desk.locator('#dismiss-shift').click();
    await desk.setViewportSize({ width: 320, height: 640 });
    console.log('PASS lost close response, one closed report, cancelled ticket counted once, history selector, empty shift');

    stage = 'operator sign-out';
    await desk.locator('#sign-out').click();
    await secondDesk.waitForURL(url + '/login');
    await secondDesk.close();
    await desk.waitForURL(url + '/login');
    await desk.waitForSelector('#password');
    await denied();
    await snap(desk, 'operator-login-320');
    check(errors === 0);
    console.log('PASS sign-out returned both desk tabs to login, desk API returned 401');
  } finally {
    if (browser) await browser.close().catch(() => {});
    await stop();
    for (const file of ['operator.json', 'tariff.json', 'tariff.json.tmp', 'shifts.json', 'shifts.json.tmp', 'station-07.json', 'station-07.json.lock', 'station-07.json.tmp']) {
      const path = join(work, file);
      if (existsSync(path)) unlinkSync(path);
    }
    rmdirSync(work);
  }
}

// No assertion arguments, page contents, request bodies or Playwright logs.
run().catch(() => { console.error('FAIL ' + stage); process.exitCode = 1; });
