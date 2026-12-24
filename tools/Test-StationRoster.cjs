// Node 24, Windows PowerShell. Arguments: unpacked 0.6.4 and current server EXEs.
// The shared migration fixture owns the synthetic 0.6.4 source. No live directory is accepted.
const { spawnSync } = require('node:child_process');
const { randomUUID } = require('node:crypto');
const { existsSync, lstatSync, mkdtempSync, readdirSync, readFileSync, rmdirSync, unlinkSync } = require('node:fs');
const { tmpdir } = require('node:os');
const { join, resolve } = require('node:path');
const { isDeepStrictEqual } = require('node:util');
const { setupOperator } = require('./OperatorTest.cjs');
const {
  migration, cleanup, withServer, setupStations, legacyVisit, signIn, connectStations,
  unchanged, check, secret, phase, command, ids, profile, desk, guest
} = require('./StationMigrationKit.cjs');

const equal = (actual, expected) => check(isDeepStrictEqual(actual, expected));
const roster = ['07', '08', '09', '10', '11'];
const shift = '/api/desk/shift';
const tariff = '/api/desk/tariff';

function cli(exe, args, cwd, success = true, env = process.env) {
  const result = spawnSync(exe, args, {
    cwd, env, windowsHide: true, timeout: 20000, encoding: 'utf8'
  });
  check(!result.error && result.status !== null && (result.status === 0) === success);
  check(!result.stdout.includes('YORIKADO_URL='));
}

function files(dir) {
  return readdirSync(dir, { recursive: true }).sort().map(name => {
    const file = join(dir, name);
    const stat = lstatSync(file);
    check(stat.isDirectory() || stat.isFile());
    return [name, stat.isFile() ? readFileSync(file) : null];
  });
}

function checkRoster(dir, expected) {
  const names = expected.map(id => 'station-' + id + '.json').sort();
  equal(readdirSync(join(dir, 'profiles')).sort(), names);
  equal(readdirSync(dir).filter(name => /^station-.*\.json$/.test(name)).sort(), names);
  const credentials = {};
  for (const id of expected) {
    const data = JSON.parse(readFileSync(join(dir, profile(id)), 'utf8'));
    check(data.stationId === id);
    credentials[id] = secret(data.secret);
  }
  check(new Set(Object.values(credentials)).size === expected.length);
  return credentials;
}

// The original kit handles 07/08. Only remove extra fixture files of the exact station format.
function cleanupRoster(dir) {
  check(lstatSync(dir).isDirectory());
  for (const folder of [dir, join(dir, 'profiles')]) {
    if (!existsSync(folder)) continue;
    check(lstatSync(folder).isDirectory());
    for (const name of readdirSync(folder)) {
      if (/^station-[0-9]{2}\.json(?:\.lock|\.tmp)?$/.test(name)) unlinkSync(join(folder, name));
    }
  }
  cleanup(dir);
}

async function absent(call, id, operator, station) {
  await call(desk(id), operator, undefined, 404);
  await call(desk(id) + '/operations', operator, undefined, 404);
  await call(guest(id), station, undefined, 404);
  await call(guest(id) + '/connect', {}, {}, 404);
  for (const [path, credentials] of [[desk(id), operator], [guest(id), station]])
    await call(path + '/commands', credentials, {}, 404);
}

async function roleChecks(call, dir, password, keys) {
  const operator = await signIn(call, password);
  const station = await connectStations(call, dir);
  await absent(call, '12', operator, station['07']);
  const extra = roster.slice(2);
  for (const id of extra) {
    phase('five stations, profile binding ' + id);
    const path = guest(id) + '/connect';
    for (const other of roster.filter(key => key !== id))
      await call(path, {}, { secret: keys[other] }, 401);
    const token = await call(path, {}, { secret: keys[id] });
    check(token.tokenType === 'Bearer');
    station[id] = { bearer: secret(token.accessToken) };
    if (token.refreshToken) secret(token.refreshToken);
  }

  // Keep a valid 07 ticket outstanding while each other station submits its own request.
  const seven = await call(desk('07'), operator);
  const control = (await call(desk('07') + '/commands', operator,
    command(seven, 'issue', { minutes: 30, tariffRevision: seven.tariff.revision }))).state;
  secret(control.code);
  secret(control.sessionId);
  for (const id of extra) {
    phase('five stations, permissions ' + id);
    const front = desk(id) + '/commands';
    const client = guest(id) + '/commands';
    const free = await call(desk(id), operator);
    check(free.stationId === id && free.status === 'free');
    const issue = command(free, 'issue', { minutes: 60, tariffRevision: free.tariff.revision });
    await call(desk(id), station[id], undefined, 401);
    await call(front, station[id], issue, 401);
    await call(client, station[id], issue, 400);
    const ticket = (await call(front, operator, issue)).state;
    check(ticket.stationId === id && ticket.status === 'issued' && /^\d{6}$/.test(ticket.code));
    secret(ticket.sessionId);
    const view = await call(guest(id), station[id]);
    check(view.stationId === id && view.sessionId === ticket.sessionId && !view.code && !view.events.length);
    const redeem = command(view, 'redeem', { code: secret(ticket.code) });
    check(ticket.code !== control.code);
    await call(client, station[id], command(view, 'redeem', { code: control.code }), 400);
    unchanged(await call(desk('07'), operator), control);
    for (const auth of [{}, operator]) {
      await call(guest(id), auth, undefined, 401);
      await call(client, auth, redeem, 401);
    }
    for (const other of roster.filter(key => key !== id)) {
      await call(guest(other), station[id], undefined, 403);
      await call(client, station[other], redeem, 403);
    }
    unchanged(await call(desk(id), operator), ticket);
    const accepted = await call(client, station[id], redeem);
    check(!accepted.replayed && accepted.state.stationId === id && accepted.state.status === 'active');
    check(accepted.state.sessionId === ticket.sessionId);
    const active = await call(desk(id), operator);
    for (const input of [command(active, 'end'), command(active, 'extend', { minutes: 30, tariffRevision: 1 })]) {
      await call(front, station[id], input, 401);
      await call(client, station[id], input, 400);
    }
    unchanged(await call(desk(id), operator), active);
  }
  await call(desk('07') + '/commands', operator, command(control, 'end'));
  console.log('PASS valid guests on 09, 10 and 11 rejected the live 07 code without changing either ticket');
  for (const id of ids) check((await call(desk(id), operator)).status === 'free');
  console.log('PASS 09 through 11 reject other profiles, tokens and operator cookies, accept own tickets only, deny desk actions');
  console.log('PASS unconfigured 12 has no desk, operations, connection or station command routes');
}

async function setupChecks(exe) {
  const valid = [ids, ['07', '99'], ['99', '07', '01'], ['07', '01', '09', '99'], roster];
  for (const expected of valid) {
    const dir = mkdtempSync(join(tmpdir(), 'yorikado-roster-'));
    try {
      const password = secret(await setupOperator(exe, dir));
      const enroll = (list, success) =>
        cli(exe, ['--setup-stations', '--station-ids', list, '--data-dir', dir], dir, success);
      if (expected === ids) {
        phase('invalid station lists');
        const before = files(dir);
        for (const list of ['', '07', '07,08,09,10,11,12', '01,08', '07,07', '07,09,09',
          '07,00', '07,100', '07,8', '07,AA', '07,０８', '07,٠٨', '07,,08', '07,08,']) {
          enroll(list, false);
          equal(files(dir), before);
        }
        cli(exe, ['--station-ids', roster.join(','), '--data-dir', dir, '--port', '0'], dir, false);
        equal(files(dir), before);
        console.log('PASS invalid rosters and station IDs without enrollment refused, no additional files');
        phase('legacy default pair');
        setupStations(exe, dir, true);
      } else {
        phase('explicit enrollment for ' + expected.length + ' stations');
        enroll(expected.join(','), true);
      }
      const keys = checkRoster(dir, expected);
      if (expected === roster) {
        phase('repeat enrollment');
        const before = files(dir);
        enroll(roster.join(','), false);
        enroll('07,12', false);
        equal(files(dir), before);
        console.log('PASS default pair, explicit sizes 2 through 5 including 01 and 99, reenrollment retained all files');
        await withServer(exe, dir, call => roleChecks(call, dir, password, keys));
      }
    } finally { cleanupRoster(dir); }
  }
}

async function seed(call, operator, source) {
  phase('paired 0.6.4 source');
  const stations = await connectStations(call, source);
  const visits = {};
  await call(shift, operator, { action: 'open', expectedRevision: 0, operationId: secret(randomUUID()) });
  for (const id of ids) visits[id] = await legacyVisit(call, operator, id, id === '07' ? 60 : 120, stations[id]);
  const rate = await call(tariff, operator, { expectedRevision: 1, hourlyKopecks: 24150 });
  check(rate.revision === 2 && rate.hourlyKopecks === 24150);
  const summary = await call(shift, operator);
  check(summary.activeNumber === 1 && summary.report.count === 4 && summary.report.amountKopecks === 72000);
  return { source, rate, visits, summary };
}

function requireV1(root, oldExe) {
  const script = String.raw`
    $ErrorActionPreference = 'Stop'
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($env:YORIKADO_TEST_LEGACY_EXE)
    if ($version.FileMajorPart -ne 0 -or $version.FileMinorPart -ne 6 -or $version.FileBuildPart -ne 4) {
      throw 'Expected 0.6.4'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $PWD 'pair.ybak'))
    try {
      $reader = [IO.StreamReader]::new($archive.GetEntry('manifest.json').Open())
      try { $index = $reader.ReadToEnd() | ConvertFrom-Json }
      finally { $reader.Dispose() }
      if ($index.formatVersion -ne 1 -or $index.paired -ne $true -or !$index.hasTariff -or !$index.hasShifts) {
        throw 'Expected a v1 pair'
      }
    }
    finally { $archive.Dispose() }
  `;
  cli('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script], root, true,
    { ...process.env, YORIKADO_TEST_LEGACY_EXE: oldExe });
}

async function verify({ newExe, saved, assertOriginal }) {
  const root = mkdtempSync(join(tmpdir(), 'yorikado-v1-'));
  const archive = join(root, 'pair.ybak');
  const restored = join(root, 'restored');
  try {
    phase('real 0.6.4 format v1 backup');
    const oldExe = resolve(process.argv[2]);
    cli(oldExe, ['--backup', archive, '--data-dir', saved.source], root);
    requireV1(root, oldExe);
    const original = readFileSync(archive);
    phase('v1 verification and restore with current server');
    cli(newExe, ['--verify-backup', archive], root);
    cli(newExe, ['--restore', archive, '--data-dir', restored], root);
    check(readFileSync(archive).equals(original));
    assertOriginal(saved.source);
    checkRoster(restored, ids);
    check(!existsSync(join(restored, 'operator.json')));
    const password = secret(await setupOperator(newExe, restored));
    phase('restored v1 pair');
    await withServer(newExe, restored, async call => {
      const operator = await signIn(call, password);
      const stations = await connectStations(call, restored);
      for (const id of roster.slice(2)) await absent(call, id, operator, stations['07']);
      for (const id of ids) {
        const visit = saved.visits[id];
        unchanged(await call(desk(id), operator), visit.state);
        const view = await call(guest(id), stations[id]);
        check(view.stationId === id && view.status === 'active' && view.sessionId === visit.state.sessionId);
        check(view.endsAtUtc === visit.state.endsAtUtc && view.remainingSeconds > 0);
        const repeat = await call(desk(id) + '/commands', operator, visit.extension);
        check(repeat.replayed === true);
        unchanged(repeat.state, visit.state);
      }
      equal(await call(tariff, operator), saved.rate);
      equal(await call(shift, operator), saved.summary);
    });
    console.log('PASS original 0.6.4 format v1 archive verified and restored to 07 and 08 only, visits, deadlines, receipts, rate and shift preserved');
  } finally {
    if (existsSync(restored)) cleanupRoster(restored);
    if (existsSync(archive)) unlinkSync(archive);
    rmdirSync(root);
  }
  await setupChecks(newExe);
}

migration({ paired: true, seed, verify });
