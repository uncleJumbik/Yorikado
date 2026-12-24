// Drives only the packaged EXEs supplied by the caller and their own loopback server.
// The 0.6.0 regression deliberately runs with no station profiles or new CLI switches.
const { setupOperator, loginOperator } = require('./OperatorTest.cjs');
const { chromium } = require('playwright-core');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const { createInterface } = require('node:readline');
const { resolve, join } = require('node:path');
const { tmpdir } = require('node:os');
const { mkdtempSync, mkdirSync, existsSync, unlinkSync, rmdirSync, readFileSync, copyFileSync } = require('node:fs');

function check(ok) { if (!ok) throw new Error('Station check failed'); }

function localTime(value) {
  const d = new Date(value);
  return [d.getHours(), d.getMinutes(), d.getSeconds()].map(x => String(x).padStart(2, '0')).join(':');
}

async function timed(promise, ms = 15000) {
  let timer;
  try {
    return await Promise.race([promise, new Promise((_, fail) => {
      timer = setTimeout(() => fail(new Error('Station timeout')), ms);
    })]);
  } finally { clearTimeout(timer); }
}

function cleanup(work, paired, ids) {
  const remove = path => { if (existsSync(path)) unlinkSync(path); };
  remove(join(work, 'operator.json'));
  remove(join(work, 'shifts.json'));
  remove(join(work, 'shifts.json.tmp'));
  for (const id of ids) {
    if (paired) for (const view of ['active', 'apps', 'stale']) remove(join(work, 'wpf-' + id + '-' + view + '.png'));
    for (const suffix of ['', '.lock', '.tmp']) remove(join(work, 'station-' + id + '.json' + suffix));
  }
  if (paired) {
    remove(join(work, 'stations.json'));
    remove(join(work, 'stations.json.tmp'));
    remove(join(work, 'tariff.json'));
    remove(join(work, 'tariff.json.tmp'));
    const profiles = join(work, 'profiles');
    if (existsSync(profiles)) {
      for (const id of ids) remove(join(profiles, 'station-' + id + '.json'));
      rmdirSync(profiles);
    }
  }
  rmdirSync(work);
}

function runStationTest(paired, scenario, createHttpClient, launchRoot) {
  let stage = 'initialization';
  function step(label) { stage = label; }
  // Never echo command payloads, response bodies, Playwright diagnostics or UIA exceptions.
  return execute(paired, scenario, step, createHttpClient, launchRoot).catch(() => {
    console.error('FAIL ' + stage);
    process.exitCode = 1;
  });
}

async function execute(paired, scenario, step, createHttpClient, launchRoot) {
  const wpfIds = paired ? ['07', '08'] : ['07'];
  const ids = createHttpClient ? [...wpfIds, '09', '10', '11'] : wpfIds;
  check(!createHttpClient || paired);
  // Only the launch test supplies a private package copy containing synthetic mappings.
  check(!launchRoot || (paired && !createHttpClient));
  const root = launchRoot ?? resolve(process.argv[2]);
  const serverExe = join(root, 'Server', 'Yorikado.Server.exe');
  const appExe = join(root, 'Client', 'Yorikado.exe');
  check(existsSync(serverExe) && existsSync(appExe));
  const scratch = mkdtempSync(join(tmpdir(), 'yorikado-wpf-'));
  const source = join(scratch, 'source');
  const archive = join(scratch, 'visits.ybak');
  const restored = join(scratch, 'restored');
  let work = source;
  mkdirSync(source);
  const profile = id => join(work, 'profiles', 'station-' + id + '.json');
  const children = new Map(), clients = new Map(), secrets = new Set();
  let browser, desk, server, password, url, port, output = '', csrfObserved = false;
  const running = p => p.pid && p.exitCode === null && p.signalCode === null;

  // Resolve on demand so the portable test can inspect only its current EXEs after restore.
  function processId(id) {
    const child = id === 'server' ? server : clients.get(id)?.client;
    check(child && running(child));
    return child.pid;
  }

  function launch(file, args, isDriver = false) {
    const child = spawn(file, args, { cwd: work, windowsHide: true });
    children.set(child, new Promise(done => child.once('close', done)));
    child.on('error', () => {}); // Spawn and exit checks below report only the current stage.
    child.stdin.on('error', () => {});
    if (!isDriver) child.stdout.on('data', data => output += data);
    child.stderr.on('data', data => output += data);
    return child;
  }

  async function cleanExit(child) {
    check(await timed(children.get(child)) === 0 && child.signalCode === null);
  }

  async function offlineCommand(...args) {
    const child = launch(serverExe, args);
    child.stdin.end();
    await cleanExit(child);
  }

  function rememberProfiles() {
    check(existsSync(join(work, 'stations.json')));
    for (const id of ids) {
      const data = JSON.parse(readFileSync(profile(id), 'utf8').replace(/^\uFEFF/, ''));
      check(data.stationId === id && typeof data.secret === 'string' && data.secret.length === 64);
      // Restored stations must not reuse any of the original profile secrets.
      check(!secrets.has(data.secret));
      for (const value of Object.values(data)) if (typeof value === 'string' && value.length >= 24) secrets.add(value);
    }
  }

  async function terminate(child) {
    if (running(child)) check(child.kill());
    await timed(children.get(child));
    check(!running(child));
  }

  async function startServer(requestedPort) {
    const args = ['--port', requestedPort, '--data-dir', work];
    if (paired) args.push('--stop-on-stdin-close');
    server = launch(serverExe, args);
    let status = '';
    return timed(new Promise((done, fail) => {
      server.once('error', fail);
      server.once('exit', () => fail(new Error('Server exited')));
      server.stdout.on('data', data => {
        status += data;
        const match = status.match(/^YORIKADO_URL=(http:\/\/127\.0\.0\.1:\d+)\r?\n/m);
        if (match) done(match[1]);
      });
    }));
  }

  async function stopServer() {
    check(running(server));
    if (paired) {
      server.stdin.end();
      await cleanExit(server);
    } else {
      await terminate(server); // Preserve the abrupt process-loss scenario.
    }
  }

  async function open(id) {
    check(ids.includes(id) && !clients.has(id));
    if (!wpfIds.includes(id)) {
      const data = JSON.parse(readFileSync(profile(id), 'utf8').replace(/^\uFEFF/, ''));
      check(data.stationId === id);
      const http = createHttpClient(url, data, value => secrets.add(value));
      clients.set(id, { http });
      return;
    }
    const args = ['--station', id, '--port', port, '--windowed'];
    if (paired) args.push('--station-profile', profile(id));
    const client = launch(appExe, args);
    await once(client, 'spawn');
    const driverArgs = ['-NonInteractive', '-STA', '-File', join(__dirname, 'Station-WpfDriver.ps1'),
      '-ClientPid', String(client.pid)];
    if (paired) driverArgs.push('-StationId', id);
    if (launchRoot) driverArgs.push('-AppTests');
    const driver = launch('powershell.exe', driverArgs, true);
    await once(driver, 'spawn');
    const lines = createInterface({ input: driver.stdout })[Symbol.asyncIterator]();
    clients.set(id, { client, driver, lines });
  }

  async function ui(id, action, arg = '') {
    step('WPF ' + id + ' / ' + action);
    const { client, driver, lines } = clients.get(id);
    check(running(client) && running(driver));
    // The guest code travels only through the private driver pipe.
    driver.stdin.write(action + (arg ? ' ' + arg : '') + '\n');
    check((await timed(lines.next(), 25000)).value === 'PASS');
  }

  // The HTTP clients only report states seen by their own periodic guest GETs.
  async function observe(id, status, expected) {
    const { http } = clients.get(id);
    if (http) {
      step('HTTP guest ' + id + ' / ' + status);
      return http.waitFor(status, expected);
    }
    if (status !== 'active') return ui(id, status.toUpperCase());
    // The driver accepts a whole-minute upper bound. Offline time counts against a visit.
    const limit = createHttpClient
      ? Math.ceil((Date.parse(expected.endsAtUtc) - Date.now()) / 60000)
      : work === restored ? Math.ceil(expected.remainingSeconds / 60) : expected.minutes;
    await ui(id, 'ACTIVE', limit + ' ' + localTime(expected.endsAtUtc));
  }

  async function capture(id, dir, view = 'active') {
    check(paired && clients.has(id));
    check(view === 'active' || (launchRoot && ['apps', 'stale'].includes(view)));
    await ui(id, view === 'active' ? 'CAPTURE' : 'CAPTURE' + view.toUpperCase());
    const name = 'wpf-' + id + '-' + view + '.png';
    copyFileSync(join(work, name), join(dir, work === restored ? 'restored-' + name : name));
  }

  async function close(id) {
    const { client, driver, http } = clients.get(id);
    if (http) {
      await http.stop();
      clients.delete(id);
      return;
    }
    await ui(id, 'QUIT');
    await cleanExit(driver);
    if (paired) await cleanExit(client); // The PID-bound driver closes its identified window.
    else await terminate(client);
    clients.delete(id);
  }

  async function signIn() {
    step('operator sign-in');
    await loginOperator(desk, url, password);
    for (const cookie of await desk.context().cookies()) secrets.add(cookie.value);
  }

  // Always address the current process. The restored instance binds its own ephemeral port.
  async function readDesk(path) {
    const response = await desk.request.get(url + '/api/desk/' + path, { maxRedirects: 0 });
    try {
      check(response.status() === 200);
      return await response.json();
    } finally { await response.dispose(); }
  }

  async function snapshot(id) {
    step('desk snapshot ' + id);
    const state = await readDesk(id);
    check(state.stationId === id);
    for (const value of [state.sessionId, state.code, state.endsAtUtc]) if (value) secrets.add(value);
    return state;
  }

  async function select(id, phase) {
    step('select ' + id + ' / ' + phase);
    if (paired) {
      const selector = desk.locator('#station-select');
      if (await selector.inputValue() !== id) {
        const destination = loc => loc.origin === url && loc.pathname === '/' &&
          (loc.searchParams.get('station') || '07') === id;
        await Promise.all([
          desk.waitForURL(destination, { waitUntil: 'domcontentloaded' }),
          selector.selectOption(id)
        ]);
      }
      await desk.waitForFunction(expected => document.querySelector('#station-select')?.value === expected, id);
    }
    await desk.locator('#phase.' + phase).filter({ hasText: /\S/ }).waitFor();
    await desk.waitForSelector('#connection.online');
  }

  async function submit(id, selector, action, status, expected) {
    if (!createHttpClient) return desk.locator(selector).click();
    // Start watching before the click. No request or response body enters the measurements.
    const path = url + '/api/desk/' + id + '/commands';
    const ack = desk.waitForResponse(r => r.url() === path && r.request().method() === 'POST').then(async response => {
      const accepted = performance.now();
      check(response.status() === 200);
      await observe(id, status, expected);
      return { accepted, seen: performance.now() };
    });
    const click = performance.now();
    const [{ accepted, seen }] = await Promise.all([ack, desk.locator(selector).click()]);
    const kind = wpfIds.includes(id) ? 'UIA' : 'HTTP';
    console.log('METRIC ' + action + ' station=' + id + ' via=' + kind +
      ' click_to_observed_ms=' + Math.round(seen - click) + ' ack_to_observed_ms=' + Math.round(seen - accepted));
  }

  async function issue(id, minutes, beforeApply) {
    await select(id, 'free');
    if (minutes !== 60) await desk.locator('label:has([name=minutes][value="' + minutes + '"])').click();
    check(await desk.locator('[name=minutes]:checked').inputValue() === String(minutes));
    if (beforeApply) await beforeApply();
    await submit(id, '#apply', 'issue', 'issued');
    await desk.waitForSelector('#issued-code');
    const code = await desk.locator('#issued-code').textContent();
    check(/^\d{6}$/.test(code));
    secrets.add(code);
    if (!createHttpClient) await ui(id, 'ISSUED');
    const ticket = await snapshot(id);
    check(ticket.status === 'issued' && ticket.sessionId && ticket.minutes === minutes && ticket.code === code);
    return ticket;
  }

  async function verify(expected) {
    const id = expected.stationId;
    const current = await snapshot(id);
    check(current.status === expected.status && current.revision === expected.revision &&
      current.sessionId === expected.sessionId && current.endsAtUtc === expected.endsAtUtc &&
      current.minutes === expected.minutes && current.code === expected.code);
    if (createHttpClient || (work === restored && current.status === 'active')) {
      check(current.stationOnline && current.startedAtUtc === expected.startedAtUtc);
      if (current.status === 'active') {
        const left = (Date.parse(expected.endsAtUtc) - Date.parse(current.serverNowUtc)) / 1000;
        check(current.remainingSeconds > 0 && Math.abs(current.remainingSeconds - left) <= 1);
      }
    }
    await observe(id, expected.status, current);
  }

  async function redeem(ticket) {
    const id = ticket.stationId;
    await select(id, 'issued');
    const { http } = clients.get(id);
    if (http) await http.redeem(ticket);
    else await ui(id, 'ENTER', ticket.code);
    await desk.waitForSelector('#duration.extend');
    const active = await snapshot(id);
    check(active.sessionId === ticket.sessionId && active.revision === ticket.revision + 1);
    check(active.status === 'active' && !active.code && active.minutes === ticket.minutes);
    check(Date.parse(active.endsAtUtc) - Date.parse(active.startedAtUtc) === ticket.minutes * 60000);
    await verify(active);
    return active;
  }

  async function extend(active) {
    const id = active.stationId;
    await select(id, 'active');
    check(await desk.locator('[name=minutes]:checked').inputValue() === '30');
    await submit(id, '#apply', 'extend', 'active', {
      sessionId: active.sessionId, revision: active.revision + 1,
      endsAtUtc: new Date(Date.parse(active.endsAtUtc) + 1800000).toISOString()
    });
    await desk.getByText('Добавлено 30 мин', { exact: false }).waitFor();
    const next = await snapshot(id);
    check(next.sessionId === active.sessionId && next.status === 'active' && next.minutes === active.minutes + 30);
    check(next.revision === active.revision + 1 && Date.parse(next.endsAtUtc) - Date.parse(active.endsAtUtc) === 1800000);
    await verify(next);
    return next;
  }

  async function observeRecovery(visit, started, action) {
    const id = visit.stationId;
    await observe(id, visit.status, visit);
    if (createHttpClient) console.log('METRIC ' + action + ' station=' + id +
      ' via=' + (wpfIds.includes(id) ? 'UIA' : 'HTTP') +
      ' server_spawn_to_observed_ms=' + Math.round(performance.now() - started));
  }

  async function restart(visits, whileOffline) {
    step('stop server');
    await stopServer();
    for (const visit of visits) await observe(visit.stationId, visit.status === 'issued' ? 'locked' : 'stale');
    if (whileOffline) await whileOffline();
    step('restart server and require operator login');
    const started = performance.now();
    check(await startServer(port) === url);
    if (createHttpClient) await Promise.all(visits.map(visit => observeRecovery(visit, started, 'restart')));
    else for (const visit of visits) await observe(visit.stationId, visit.status, visit);
    await desk.waitForURL(url + '/login');
    await signIn();
    await desk.waitForSelector('#connection.online');
    for (const visit of visits) await verify(visit);
  }

  async function restoreFromBackup(visits) {
    check(paired && work === source && clients.size === ids.length);
    step('disconnect original operator');
    await desk.goto('about:blank');
    await desk.context().clearCookies();
    for (const id of ids) await close(id);
    step('stop original server before backup');
    await stopServer();

    step('create offline backup');
    check(!existsSync(archive));
    await offlineCommand('--backup', archive, '--data-dir', source);
    step('verify offline backup');
    await offlineCommand('--verify-backup', archive);
    step('restore to a new directory');
    check(!existsSync(restored));
    await offlineCommand('--restore', archive, '--data-dir', restored);
    work = restored;
    rememberProfiles();
    check(!existsSync(join(work, 'operator.json')));

    step('set up a new operator on the restored instance');
    password = await setupOperator(serverExe, work);
    check(!secrets.has(password));
    secrets.add(password);
    step('start restored instance');
    const started = performance.now();
    url = await startServer('0');
    port = new URL(url).port;
    if (createHttpClient) {
      await Promise.all(visits.map(async visit => {
        await open(visit.stationId);
        await observeRecovery(visit, started, 'restore');
      }));
      await signIn();
    } else {
      await signIn();
      for (const id of ids) await open(id);
    }
    for (const visit of visits) {
      await select(visit.stationId, 'active');
      await verify(visit);
    }
  }

  async function end(active) {
    const id = active.stationId;
    await select(id, 'active');
    await desk.locator('#end').click();
    if (paired) check((await desk.locator('#question').innerText()).includes(id));
    await submit(id, '#confirm', 'end', 'free', { revision: active.revision + 1 });
    if (!createHttpClient) await ui(id, 'FREE');
    const final = await snapshot(id);
    check(final.status === 'free' && !final.sessionId && final.revision === active.revision + 1);
    return final;
  }

  try {
    step('operator setup');
    password = await setupOperator(serverExe, work);
    secrets.add(password);
    if (paired) {
      step('offline station setup');
      const list = createHttpClient ? ['--station-ids', ids.join(',')] : [];
      await offlineCommand('--setup-stations', ...list, '--data-dir', work);
      rememberProfiles();
    }
    step('start server and Chrome');
    url = await startServer('0');
    port = new URL(url).port;
    browser = await chromium.launch({ channel: 'chrome', headless: true });
    desk = await browser.newPage({ locale: 'ru-RU', viewport: { width: 1586, height: 992 } });
    desk.setDefaultTimeout(15000);
    await desk.route('**/*', route =>
      new URL(route.request().url()).origin === url ? route.continue() : route.abort());
    desk.on('request', request => {
      const csrf = request.headers()['x-csrf-token'];
      if (csrf) {
        csrfObserved = true;
        secrets.add(csrf);
      }
    });
    await signIn();
    await scenario({ step, capture, desk, url, open, close, ui, signIn, select, snapshot, readDesk, ids, observe, processId,
      issue, redeem, verify, extend, restart, restoreFromBackup, end });
    step('close clients and server');
    for (const id of clients.keys()) await close(id);
    await stopServer();
    step('check console privacy');
    check(csrfObserved && [...secrets].every(value => !output.includes(value)));
    check(!output.includes('000000') && !output.includes('operationId'));
    console.log('PASS no operator password, cookies, CSRF token, issued code, session ID, deadline or operation payload in process output');
    if (paired) console.log('PASS no profile secrets in output, setup, both WPF processes, UIA helpers and server exited cleanly');
  } finally {
    for (const { http } of clients.values()) if (http) await http.stop();
    if (browser) await browser.close().catch(() => {});
    // Force termination only as a failure fallback for paired sessions. Never touch other processes.
    await Promise.all([...children.keys()].map(terminate));
    if (existsSync(archive)) unlinkSync(archive);
    cleanup(source, paired, ids);
    if (existsSync(restored)) cleanup(restored, true, ids);
    rmdirSync(scratch);
  }
}

module.exports = { runStationTest, check, localTime };
