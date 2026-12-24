// Shared, disposable migration fixture for Node 24. Accept only server executables.
// Each run creates a synthetic legacy store and upgrades a separate copy.
const { spawn, spawnSync } = require('node:child_process');
const { randomUUID } = require('node:crypto');
const { request } = require('node:http');
const { join, resolve } = require('node:path');
const { tmpdir } = require('node:os');
const { mkdtempSync, mkdirSync, copyFileSync, readFileSync, existsSync, lstatSync, unlinkSync, rmdirSync } = require('node:fs');
const { setupOperator } = require('./OperatorTest.cjs');

const desk = id => '/api/desk/' + id;
const guest = id => '/api/stations/' + id;
const ids = ['07', '08'];
const profile = id => join('profiles', 'station-' + id + '.json');
const privateValues = new Set();
let stage = 'initialization', output = '';

function phase(name) { stage = name; }
function check(ok) { if (!ok) throw new Error('test failed'); }
function secret(value) {
  check(typeof value === 'string' && value.length > 0);
  privateValues.add(value);
  return value;
}

// Use a direct IPv4 socket without a proxy or redirects. Only operator requests
// receive the cookie jar. A bearer request cannot inherit an operator cookie.
function api(port) {
  return async (path, credentials = {}, body, expected = 200) => {
    const headers = {};
    if (credentials.cookies?.size) headers.Cookie = [...credentials.cookies.values()].join('; ');
    if (credentials.csrf && body) headers['X-CSRF-TOKEN'] = credentials.csrf;
    if (credentials.bearer) headers.Authorization = 'Bearer ' + credentials.bearer;
    if (body) headers['Content-Type'] = 'application/json';
    const response = await new Promise((ok, fail) => {
      const req = request({
        hostname: '127.0.0.1', port, agent: false, path, headers,
        method: body ? 'POST' : 'GET', signal: AbortSignal.timeout(10000)
      }, ok);
      req.on('error', fail);
      req.end(body ? JSON.stringify(body) : undefined);
    });
    let text = '';
    for await (const chunk of response.setEncoding('utf8')) text += chunk;
    if (response.statusCode !== expected) {
      stage += ' HTTP ' + response.statusCode + ' expected ' + expected + ' ' + path;
      check(false);
    }
    for (const header of response.headers['set-cookie'] ?? []) {
      const pair = header.split(';')[0];
      credentials.cookies?.set(pair.split('=')[0], pair);
      const value = pair.slice(pair.indexOf('=') + 1);
      if (value) secret(value);
    }
    if (expected === 200) return JSON.parse(text);
  };
}

async function signIn(call, password) {
  const operator = { cookies: new Map() };
  const getToken = async () => secret((await call('/api/auth/token', operator)).token);
  operator.csrf = await getToken();
  await call('/api/auth/login', operator, { password }, 204);
  operator.csrf = await getToken();
  return operator;
}

async function withServer(exe, dir, run) {
  const child = spawn(exe, ['--port', '0', '--data-dir', dir], {
    cwd: dir, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe']
  });
  const closed = new Promise(done => child.once('close', done));
  let timer;
  try {
    const port = await new Promise((ok, fail) => {
      timer = setTimeout(() => fail(new Error()), 20000);
      child.on('error', fail);
      child.once('exit', () => fail(new Error()));
      child.stderr.on('data', data => output += data);
      let lines = '';
      child.stdout.on('data', data => {
        output += data;
        lines += data;
        const listener = lines.match(/^YORIKADO_URL=http:\/\/127\.0\.0\.1:(\d{1,5})\r?\n/m);
        if (listener) ok(Number(listener[1]));
      });
    });
    clearTimeout(timer);
    check(port > 0 && port <= 65535);
    return await run(api(port));
  } finally {
    clearTimeout(timer);
    if (child.pid && child.exitCode === null && child.signalCode === null) child.kill();
    await closed;
  }
}

function setupStations(exe, dir, allowed) {
  const result = spawnSync(exe, ['--setup-stations', '--data-dir', dir], {
    cwd: dir, windowsHide: true, timeout: 20000, encoding: 'utf8'
  });
  output += result.stdout + result.stderr;
  check(!result.error && result.status !== null && (result.status === 0) === allowed);
  check(!result.stdout.includes('YORIKADO_URL='));
}

function command(state, action, fields = {}) {
  return {
    action, sessionId: state.sessionId, expectedRevision: state.revision,
    operationId: secret(randomUUID()), ...fields
  };
}

function unchanged(actual, before) {
  // A ticking countdown, last-seen indicator and server clock are deliberately excluded.
  for (const key of ['stationId', 'revision', 'sessionId', 'status', 'minutes', 'code',
    'codeExpiresAtUtc', 'startedAtUtc', 'endsAtUtc']) check(actual[key] === before[key]);
  check(JSON.stringify(actual.events) === JSON.stringify(before.events));
}

async function legacyVisit(call, operator, id, minutes, credential = {}) {
  const initial = await call(desk(id), operator);
  check(initial.status === 'free' && initial.stationId === id);
  const issue = command(initial, 'issue', { minutes });
  const issued = (await call(desk(id) + '/commands', operator, issue)).state;
  check(issued.status === 'issued' && /^\d{6}$/.test(issued.code));
  secret(issued.sessionId);
  const redeem = command(issued, 'redeem', { code: secret(issued.code) });
  const active = (await call(guest(id) + '/commands', credential, redeem)).state;
  check(active.status === 'active' && active.minutes === minutes && active.sessionId === issued.sessionId);
  const extension = command(active, 'extend', { minutes: 30 });
  const reply = await call(desk(id) + '/commands', operator, extension);
  check(reply.replayed === false && reply.state.minutes === minutes + 30);
  check(Date.parse(reply.state.endsAtUtc) - Date.parse(active.endsAtUtc) === 1800000);
  secret(reply.state.endsAtUtc);
  return { issue, extension, state: reply.state };
}

async function connectStations(call, dir, rejectForeign = false) {
  const profiles = {};
  for (const id of ids) {
    const data = JSON.parse(readFileSync(join(dir, profile(id)), 'utf8'));
    check(data.stationId === id);
    profiles[id] = secret(data.secret);
  }
  check(profiles['07'] !== profiles['08']);
  const station = {};
  for (const id of ids) {
    const path = guest(id) + '/connect';
    const other = id === '07' ? '08' : '07';
    if (rejectForeign) await call(path, {}, { secret: profiles[other] }, 401);
    const token = await call(path, {}, { secret: profiles[id] });
    check(token.tokenType === 'Bearer');
    station[id] = { bearer: secret(token.accessToken) };
    if (token.refreshToken) secret(token.refreshToken);
  }
  return station;
}

function cleanup(dir) {
  if (!dir || !lstatSync(dir).isDirectory()) return;
  const profiles = join(dir, 'profiles');
  if (existsSync(profiles)) {
    check(lstatSync(profiles).isDirectory());
    for (const id of ['07', '08']) {
      const file = join(dir, profile(id));
      if (existsSync(file)) unlinkSync(file);
    }
    rmdirSync(profiles);
  }
  for (const name of ['operator.json', 'stations.json', 'station-07.json', 'station-08.json', 'tariff.json', 'shifts.json']) {
    for (const suffix of ['', '.lock', '.tmp']) {
      const file = join(dir, name + suffix);
      if (existsSync(file)) unlinkSync(file);
    }
  }
  rmdirSync(dir);
}

async function run({ paired = false, seed, verify }) {
  check(process.argv.length === 4);
  const [oldExe, newExe] = process.argv.slice(2).map(file => resolve(file));
  check(oldExe !== newExe && existsSync(oldExe) && existsSync(newExe));
  let source, copy;
  try {
    phase('old server synthetic visit');
    source = mkdtempSync(join(tmpdir(), 'yorikado-old-'));
    const password = secret(await setupOperator(oldExe, source));
    const files = ['operator.json', 'station-07.json'];
    if (paired) {
      setupStations(oldExe, source, true);
      files.push('stations.json', 'station-08.json', ...ids.map(profile));
    }
    const saved = await withServer(oldExe, source, async call => {
      const operator = await signIn(call, password);
      return { ...await seed(call, operator, source), operator };
    });

    phase('isolated data copy');
    if (existsSync(join(source, 'tariff.json'))) files.push('tariff.json');
    if (existsSync(join(source, 'shifts.json'))) files.push('shifts.json');
    copy = mkdtempSync(join(tmpdir(), 'yorikado-copy-'));
    if (paired) mkdirSync(join(copy, 'profiles'));
    const originals = files.map(name => readFileSync(join(source, name)));
    for (const name of files) copyFileSync(join(source, name), join(copy, name));
    const assertOriginal = dir => files.forEach((name, i) =>
      check(readFileSync(join(dir, name)).equals(originals[i])));
    assertOriginal(copy);
    await verify({ newExe, copy, password, saved, assertOriginal });

    phase('source integrity and process output');
    assertOriginal(source);
    check([...privateValues].every(value => !output.includes(value)));
    console.log('PASS source files unchanged, no captured credentials, codes or visit IDs in server output');
    phase('cleanup');
  } finally {
    try { cleanup(copy); } finally { cleanup(source); }
  }
  console.log('PASS all migration servers stopped and both temporary stores removed');
}

// Keep exception details, process output, paths containing user names and requests private.
function migration(options) {
  run(options).catch(() => { console.error('FAIL migration ' + stage); process.exitCode = 1; });
}

module.exports = {
  migration, cleanup, withServer, setupStations, legacyVisit, signIn, connectStations, unchanged,
  check, secret, phase, command, ids, profile, desk, guest
};
