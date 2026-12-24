// Usage: node tools/Test-FiveStations.cjs <directory containing Client/ and Server/>
// One PC: Chrome, two packaged WPF processes and three independent loopback guests.
const { request } = require('node:http');
const { randomUUID } = require('node:crypto');
const { setTimeout: delay } = require('node:timers/promises');
const { mkdirSync, mkdtempSync } = require('node:fs');
const { join, resolve } = require('node:path');
const { runStationTest, check, localTime } = require('./StationTestKit.cjs');

const pollMs = 1000;

function createHttpClient(url, profile, protect) {
  const { stationId, secret } = profile;
  const { port } = new URL(url);
  check(url === 'http://127.0.0.1:' + port && ['09', '10', '11'].includes(stationId));
  const path = '/api/stations/' + stationId;
  let token, latest, pending, timer, lastRead = 0, stopped = false, failed = false;

  // No shared cookie jar, redirects or persistent sockets. A transport outage invalidates
  // the last view immediately. Only the polling loop can initiate a new connection.
  function send(suffix, body) {
    const headers = {};
    if (body) headers['Content-Type'] = 'application/json';
    if (token) headers.Authorization = 'Bearer ' + token;
    return new Promise(resolve => {
      const req = request({
        host: '127.0.0.1', port, agent: false, path: path + suffix, headers,
        method: body ? 'POST' : 'GET', signal: AbortSignal.timeout(3500)
      }, response => {
        let text = '';
        response.setEncoding('utf8');
        response.on('data', chunk => text += chunk);
        response.on('error', () => resolve(null));
        response.on('end', () => resolve({ status: response.statusCode, text }));
      });
      req.on('error', () => resolve(null));
      req.end(body ? JSON.stringify(body) : undefined);
    });
  }

  async function poll() {
    if (!token) {
      const reply = await send('/connect', { secret });
      if (!reply) return null;
      check(reply.status === 200);
      const auth = JSON.parse(reply.text);
      check(auth.tokenType === 'Bearer' && typeof auth.accessToken === 'string' && auth.accessToken.length);
      token = auth.accessToken;
      protect(token);
      if (auth.refreshToken) protect(auth.refreshToken);
    }
    const reply = await send('');
    if (!reply) return null;
    if (reply.status === 401) {
      token = null;
      return null;
    }
    check(reply.status === 200);
    const state = JSON.parse(reply.text);
    check(state.stationId === stationId && !state.code && ['free', 'issued', 'active'].includes(state.status));
    if (state.status === 'active') {
      const seconds = (Date.parse(state.endsAtUtc) - Date.parse(state.serverNowUtc)) / 1000;
      check(state.remainingSeconds > 0 && Math.abs(state.remainingSeconds - seconds) <= 1);
    }
    return state;
  }

  function tick() {
    pending = poll().then(state => {
      latest = state;
      lastRead = performance.now();
    }).catch(() => { failed = true; }).finally(() => {
      if (!stopped && !failed) timer = setTimeout(tick, pollMs);
    });
  }
  tick();

  async function waitFor(status, expected) {
    const until = performance.now() + 15000;
    while (performance.now() < until) {
      check(!failed && !stopped);
      if (status === 'stale' && latest === null) return;
      if (latest?.status === status && performance.now() - lastRead < 5000 &&
          (!expected || latest.revision === expected.revision)) {
        for (const key of ['sessionId', 'minutes', 'startedAtUtc']) {
          if (expected && key in expected) check(latest[key] === expected[key]);
        }
        if (expected?.endsAtUtc) check(Date.parse(latest.endsAtUtc) === Date.parse(expected.endsAtUtc));
        if (status === 'free') check(!latest.sessionId && !latest.endsAtUtc && !latest.remainingSeconds);
        return;
      }
      await delay(25);
    }
    throw new Error('Station observation timeout');
  }

  async function redeem(ticket) {
    check(ticket.stationId === stationId);
    await waitFor('issued', ticket);
    const operationId = randomUUID();
    protect(operationId);
    const reply = await send('/commands', {
      operationId, action: 'redeem', expectedRevision: latest.revision,
      sessionId: latest.sessionId, code: ticket.code
    });
    check(reply?.status === 200);
    const { state, replayed } = JSON.parse(reply.text);
    check(replayed === false && state.stationId === stationId && state.status === 'active' &&
      state.sessionId === ticket.sessionId && !state.code);
    // Never use the POST result as a substitute for the next periodic guest read.
  }

  async function stop() {
    stopped = true;
    clearTimeout(timer);
    await pending;
  }
  return { waitFor, redeem, stop };
}

runStationTest(true, async ({ step, desk, capture, ids, open, observe, select, readDesk,
  issue, redeem, verify, extend, restart, restoreFromBackup, end }) => {
  const root = resolve(__dirname, '../artifacts');
  mkdirSync(root, { recursive: true });
  const dir = mkdtempSync(join(root, 'five-stations-'));
  const minutes = { '07': 60, '08': 30, '09': 120, '10': 180, '11': 60 };
  const shift = desk.locator('#shift-dialog');
  const verifyAll = states => Promise.all(states.map(verify));
  const quote = amount => desk.locator('#quote[data-kopecks="' + amount + '"]').filter({ hasText: /\S/ }).waitFor();
  const elapsed = (name, start) => console.log('METRIC ' + name + ' all_five_ms=' + Math.round(performance.now() - start));

  async function checkSelector() {
    await desk.locator('#station-select').waitFor();
    const options = await desk.locator('#station-select option').evaluateAll(nodes => nodes.map(n => n.value));
    check(options.join(',') === '07,08,09,10,11' && options.join(',') === ids.join(','));
  }

  async function captureDesk(name, report = false) {
    step('capture ' + name);
    await desk.evaluate(() => document.fonts.ready);
    check(await desk.evaluate(() => !document.querySelector('input[type=password], #password')
      && !document.querySelector('#issued-code')?.textContent.trim()
      && !document.querySelector('#code')?.value));
    if (report) {
      // Check the visible portion of the scrollable dialog, not just DOM presence.
      check(await desk.evaluate(() => {
        const rows = [...document.querySelectorAll('#shift-rows tr, #shift-totals tr')];
        return rows.length === 6 && rows.every(row => {
          const r = row.getBoundingClientRect();
          return r.width > 0 && r.height > 0 && r.left >= 0 && r.right <= innerWidth &&
            r.top >= 0 && r.bottom <= innerHeight && [r.top + 2, r.bottom - 2].every(y =>
              [r.left + 4, r.right - 4].every(x => row.contains(document.elementFromPoint(x, y))));
        });
      }));
    }
    await desk.screenshot({
      path: join(dir, name),
      style: '#issued-code, #password, #code, input[type=password] { visibility: hidden !important; }'
    });
  }

  async function openShift() {
    await desk.locator('#open-shift').click();
    await shift.waitFor();
  }

  async function dismissShift() {
    await shift.locator('#dismiss-shift').click();
    await shift.waitFor({ state: 'hidden' });
  }

  let closedReport;
  async function reconcile(closed, image) {
    step('reconcile shift and six charges');
    if (closed) await shift.locator('#shift-report[data-status="closed"]').waitFor();
    else await shift.locator('#end-shift').waitFor();
    await shift.locator('#shift-total[data-kopecks="147075"]').filter({ hasText: /\S/ }).waitFor();
    const state = await readDesk('shift');
    const report = state.report;
    check(state.activeNumber === (closed ? null : 1) && state.lastNumber === 1 && state.revision === (closed ? 2 : 1));
    check(report.number === 1 && report.rows.length === 10 && report.entries.length === 6 &&
      report.count === 6 && report.minutes === 480 && report.amountKopecks === 147075);
    check(closed ? Date.parse(report.closedAtUtc) >= Date.parse(report.openedAtUtc) : !report.closedAtUtc);
    check((await readDesk('tariff')).hourlyKopecks === 24150);
    for (const id of ids) {
      const items = await readDesk(id + '/operations');
      check(items.length === (id === '11' ? 2 : 1));
      for (const action of ['issue', 'extend']) {
        const count = action === 'issue' || id === '11' ? 1 : 0;
        const duration = action === 'issue' ? minutes[id] : count * 30;
        const rate = action === 'issue' ? 18000 : 24150;
        const amount = duration * rate / 60;
        const row = report.rows.find(r => r.stationId === id && r.action === action);
        check(row?.count === count && row.minutes === duration && row.amountKopecks === amount);
        if (count) {
          const item = items.find(op => op.action === action);
          check(item?.stationId === id && item.minutes === duration && item.hourlyKopecks === rate &&
            item.amountKopecks === amount && item.tariffName === 'Тестовый');
          check(report.entries.some(e => e.stationId === id && e.action === action &&
            e.amountKopecks === amount && e.atUtc === item.atUtc && e.tariffRevision === item.tariffRevision));
        }
        await shift.locator('[data-station="' + id + '"][data-action="' + action +
          '"][data-kopecks="' + amount + '"]').waitFor();
      }
    }
    if (closed) {
      closedReport ??= JSON.stringify(report);
      check(JSON.stringify(report) === closedReport);
    }
    if (image) await captureDesk(image, true);
  }

  async function checkClosed(image) {
    await openShift();
    await reconcile(true, image);
    await dismissShift();
  }

  const started = performance.now();
  await desk.setViewportSize({ width: 1586, height: 1400 });
  await checkSelector();
  await Promise.all(ids.map(open));
  await Promise.all(ids.map(id => observe(id, 'free')));
  await select('07', 'free');
  await openShift();
  await shift.locator('#start-shift').click();
  await shift.locator('#shift-total[data-kopecks="0"]').waitFor();
  await dismissShift();

  console.log('PASS five local guests: 07/08 WPF via UIA, 09/10/11 independent HTTP GET every 1000 ms after previous response');
  console.log('PASS monotonic timing from Playwright click or Chrome POST 200 headers to UIA confirmation or polled guest state checked every 25 ms');
  const issueStart = performance.now();
  const visits = [];
  for (const id of ids) {
    const ticket = await issue(id, minutes[id], () => quote(minutes[id] * 300));
    visits.push(await redeem(ticket));
  }
  await verifyAll(visits);
  elapsed('issue_redeem_verify', issueStart);
  check(new Set(visits.map(v => v.sessionId)).size === 5 && new Set(visits.map(v => v.endsAtUtc)).size === 5);
  console.log('PASS five simultaneous active visits with distinct deadlines');

  await quote(9000);
  await desk.locator('#edit-tariff').click();
  await desk.locator('#hourly-price').fill('241,50');
  await desk.locator('#save-tariff').click();
  await quote(12075);
  visits[4] = await extend(visits[4]);
  await verifyAll(visits);
  console.log('PASS station 11 gained 30 minutes at the new rate, four neighboring visits unchanged');
  await select('11', 'active');
  check((await desk.locator('#active [data-deadline]').textContent()).startsWith(localTime(visits[4].endsAtUtc).slice(0, 5)));
  await captureDesk('desk-11-active.png');
  for (const id of ['07', '08']) await capture(id, dir);
  await openShift();
  await reconcile(false);
  await shift.locator('#end-shift').click();
  await shift.locator('#confirm-shift').click();
  await reconcile(true, 'five-shift.png');
  await dismissShift();
  await verifyAll(visits);
  console.log('PASS closed shift across five stations, six operations, 480 minutes, 147075 kopecks');

  const restartStart = performance.now();
  await restart(visits);
  elapsed('stop_restart_login_verify', restartStart);
  await checkSelector();
  await checkClosed();
  const restoreStart = performance.now();
  await restoreFromBackup(visits);
  elapsed('stop_backup_verify_restore_login_verify', restoreStart);
  await checkSelector();
  await checkClosed('restored-five-shift.png');
  console.log('PASS all visits, deadlines, operations, rate and closed report survived restart and offline restore with new profiles');

  const endStart = performance.now();
  const final = [];
  for (const visit of visits) {
    final.push(await end(visit));
    await verifyAll(visits.slice(final.length));
  }
  await verifyAll(final);
  elapsed('end_verify', endStart);
  await checkClosed();
  elapsed('scenario_after_login', started);
  console.log('PASS five independent guest departures, all five free, closed report unchanged');
  console.log('PASS five-station screenshots in', dir);
}, createHttpClient);
